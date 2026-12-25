using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using RevZ.Config;
using RevZ.Core.Analysis;
using RevZ.Core.AST;
using RevZ.Core.AST.ASTBuilder;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf;
using RevZ.Core.IR;
using RevZ.Core.Utils;

namespace RevZ.Core.Decompilation;

public partial class Decompiler(ElfFile file, X86CpuProfile x86CpuProfile = X86CpuProfile.RyzenZen4)
{
    private readonly CallTargetResolver _callTargetResolver = new(file);
    private readonly X86CpuProfile _cpuProfile = x86CpuProfile;
    private readonly object _decompilationGate = new();
    private Module? _module;
    private readonly Dictionary<string, IR.Function> _irFunctions = [];
    private IReadOnlyList<string> _functionNames = [];
    public DecompilationMode Mode { get; private set; }
    public ElfFile File { get; } = file;

    public Dictionary<ElfFunction, AsmInstruction[]> Asm { get; } = [];
    public Dictionary<string, Dictionary<string, string>> StackRenames { get; } = [];
    public string? CurrentFunctionName { get; set; }

    public bool RenameFunction(string oldName, string newName, out string error)
    {
        lock (_decompilationGate)
            return RenameFunctionCore(oldName, newName, out error);
    }

    private bool RenameFunctionCore(string oldName, string newName, out string error)
    {
        error = string.Empty;

        if (oldName != newName && _module?.Functions.Any(function => function.Name == newName) == true)
        {
            error = $"A function named '{newName}' already exists.";
            return false;
        }

        DecompileFunction(oldName);

        if (!SymbolRenamer.TryRenameFunction(Ast, oldName, newName, out error))
            return false;

        for (var index = 0; index < File.Functions.Length; index++)
        {
            if (File.Functions[index].Name == oldName)
                File.Functions[index] = File.Functions[index] with { Name = newName };
        }

        foreach (var entry in Asm.Where(entry => entry.Key.Name == oldName).ToArray())
        {
            Asm.Remove(entry.Key);
            Asm[entry.Key with { Name = newName }] = entry.Value;
        }

        if (StackRenames.Remove(oldName, out var renames))
            StackRenames[newName] = renames;

        if (CurrentFunctionName == oldName)
            CurrentFunctionName = newName;

        _functionNames = _functionNames.Select(name => name == oldName ? newName : name).ToArray();

        if (_irFunctions.Remove(oldName, out var irFunction))
        {
            irFunction.Name = newName;
            _irFunctions[newName] = irFunction;
        }

        if (_module is not null)
        {
            foreach (var function in _module.Functions.Where(function => function.Name == oldName))
                function.Name = newName;

            Ast.RootSyms = new SymbolTable(null);
            foreach (var function in _module.Functions)
                Ast.RootSyms.Add(Ast.GetFunctionNode(function.Name)?.Symbol
                    ?? new Symbol(SymbolKind.Function, function.Name, function.Type));
        }

        return true;
    }

    public IReadOnlyList<(string OldName, string NewName)> ApplyFunctionNaming(string naming)
    {
        var changes = new List<(string OldName, string NewName)>();
        var normalized = naming.ToLowerInvariant();

        foreach (var function in File.Functions.ToArray())
        {
            if (!IsGeneratedFunctionName(function.Name))
                continue;

            var newName = GetGeneratedFunctionName(function.Address, normalized);

            if (newName == function.Name)
                continue;

            if (RenameFunction(function.Name, newName, out _))
                changes.Add((function.Name, newName));
        }

        return changes;
    }

    private static bool IsGeneratedFunctionName(string name)
        => name.StartsWith("func0x", StringComparison.OrdinalIgnoreCase)
           || name.StartsWith("FUN_", StringComparison.OrdinalIgnoreCase)
           || name.StartsWith("sub_", StringComparison.OrdinalIgnoreCase);

    private static string GetGeneratedFunctionName(ulong address, string naming)
        => naming switch
        {
            "ghidra" => $"FUN_{address:X}",
            "ida" => $"sub_{address:X}",
            _ => $"func0x{address:X}"
        };

    private Ast? _ast;
    public Ast Ast => _ast ?? throw new Exception("Before getting Ast Decompiler needs to be ran");

#if DEBUG
    private bool _alreadyRan;
#endif

    public void Run(DecompilationMode mode = DecompilationMode.All)
    {
#if DEBUG
        Debug.Assert(!_alreadyRan, "cannot run Decompiler twice");
        _alreadyRan = true;
#endif

        Mode = mode;

        var total = Stopwatch.StartNew();
        Console.WriteLine("[Decompiler] Starting...");

        Module mod;
        switch (File.Architecture)
        {
            case ElfArch.x86:
            case ElfArch.x64:
                {
                    mod = new Module(CallingConventions.Conventions)
                    {
                        ResolveString = address => BinaryUtils.ResolveString(File, address)
                    };

                    var disassemblyMode = File.Architecture == ElfArch.x64 ? X86DisassembleMode.Bit64 : X86DisassembleMode.Bit32;
                    var pointerSize = (byte)(File.Architecture == ElfArch.x64 ? 8 : 4);
                    using var disassembler = CapstoneDisassembler.CreateX86Disassembler(disassemblyMode);

                    disassembler.EnableInstructionDetails = true;
                    disassembler.DisassembleSyntax = DisassembleSyntax.Intel;

                    var naming = ConfigManager.CurrentConfig.FunctionNaming.ToLowerInvariant();
                    FunctionDiscovery.EnsureFunctions(File, address => GetGeneratedFunctionName(address, naming));
                    var functions = File.Functions.OrderBy(f => f.Address).ToArray();
                    var noReturnTargets = functions
                        .Where(function => CallTargetResolver.IsNoReturnFunction(function.Name))
                        .Select(function => function.Address)
                        .ToHashSet();
                    var disassemblyTimer = Stopwatch.StartNew();
                    Console.WriteLine($"[Decompiler] Disassembly + IR: {functions.Length} functions");
                    for (var index = 0; index < functions.Length; index++)
                    {
                        var func = functions[index];
                        var section = File.Sections[func.SectionIndex];
                        var offset = checked((int)(func.Address - section.Header.Address));
                        var size = checked((int)func.Size);
                        var instructions = disassembler.Disassemble(
                            section.Data.AsSpan(offset, size).ToArray(),
                            (long)func.Address
                        );

                        Asm[func] = instructions.Select(x86.AsmInstruction.Translate).ToArray();
                        mod.Add(new X86IrBuilder(
                            pointerSize,
                            cpuProfile: _cpuProfile,
                            noReturnTargets: noReturnTargets,
                            hasReturnAddress: func.Address != File.EntryPoint).Build(func.Name, instructions));

                        if ((index + 1) % 1000 == 0 || index + 1 == functions.Length)
                            Console.WriteLine($"[Decompiler] Disassembly + IR: {index + 1}/{functions.Length} ({disassemblyTimer.Elapsed.TotalSeconds:F1}s)");
                    }
                    Console.WriteLine($"[Decompiler] Disassembly + IR completed in {disassemblyTimer.Elapsed.TotalSeconds:F3}s");
                    break;
                }
            default:
                throw new NotImplementedException($"ELF: arch {File.Architecture} not supported");
        }

        var phaseTimer = Stopwatch.StartNew();
        Console.WriteLine("[Decompiler] Resolving call targets...");
        _callTargetResolver.Resolve(mod, Asm.Values.SelectMany(instructions => instructions));
        Console.WriteLine($"[Decompiler] Call targets completed in {phaseTimer.Elapsed.TotalSeconds:F3}s");

        phaseTimer.Restart();
        Console.WriteLine("[Decompiler] Resolving data references...");
        ResolveDataReferences();
        Console.WriteLine($"[Decompiler] Data references completed in {phaseTimer.Elapsed.TotalSeconds:F3}s");

        phaseTimer.Restart();
        Console.WriteLine("[Decompiler] Finishing IR...");
        _module = mode == DecompilationMode.OnDemand ? mod : null;
        _functionNames = mod.Functions.Where(function => !function.IsExternal)
            .Select(function => function.Name).ToArray();

        if (mode == DecompilationMode.OnDemand)
            mod.PrepareIr();
        else
            mod.FinishIr();

        Console.WriteLine($"[Decompiler] IR completed in {phaseTimer.Elapsed.TotalSeconds:F3}s");

        var selectedFunctions = mode == DecompilationMode.All
            ? mod.Functions.Where(function => !function.IsExternal).ToArray()
            : [];

        phaseTimer.Restart();
        Console.WriteLine("[Decompiler] Building AST...");
        _ast = BuildAnnotatedAst(mod, selectedFunctions);
        Console.WriteLine($"[Decompiler] AST completed in {phaseTimer.Elapsed.TotalSeconds:F3}s");
        Console.WriteLine($"[Decompiler] Completed in {total.Elapsed.TotalSeconds:F3}s");
    }

    private Ast BuildAnnotatedAst(Module module, IReadOnlyList<IR.Function> functions, SymbolTable? symbols = null)
    {
        var comments = new Dictionary<Call, List<string>>(ReferenceEqualityComparer.Instance);
        var analyzer = new StackAnalyzer(address => BinaryUtils.ResolveString(File, address));

        foreach (var function in functions)
        {
            _irFunctions[function.Name] = function;
            var findings = AnalysisRunner.Run(new AnalysisContext(module, function), [analyzer]);

            foreach (var finding in findings.OrderBy(finding => finding.InstructionAddress))
            {
                var address = finding.InstructionAddress ?? finding.FunctionAddress;
                Console.WriteLine($"[Stack analysis] {finding.Severity} {finding.RuleId} {function.Name} @ 0x{address:X}: {finding.Message}");

                if (finding.Severity == AnalysisSeverity.Info || finding.Call is not { } call)
                    continue;

                if (!comments.TryGetValue(call, out var callComments))
                    comments.Add(call, callComments = []);

                callComments.Add($"{finding.RuleId}: {finding.Message}");
            }
        }

        return new AstBuilder(module, address => BinaryUtils.ResolveString(File, address), symbols)
        {
            GetCallComments = call => comments.TryGetValue(call, out var lines) ? [.. lines] : []
        }.Build(functions);
    }

    public string? GetFunctionIr(string name)
    {
        lock (_decompilationGate)
        {
            DecompileFunction(name);
            return _irFunctions.TryGetValue(name, out var function) ? Module.FormatFunction(function) : null;
        }
    }

    public FunctionNode? DecompileFunction(string name)
    {
        lock (_decompilationGate)
        {
            if (Ast.GetFunctionNode(name) is { } cached)
                return cached;

            var function = _module?.Functions.FirstOrDefault(function => !function.IsExternal && function.Name == name);

            if (function is null)
                return null;

            _module!.FinishFunctions([function]);
            var result = BuildAnnotatedAst(_module, [function], Ast.RootSyms).GetFunctionNode(name);

            if (result is not null)
                Ast.RootNodes.Add(result);

            return result;
        }
    }

    public Task<FunctionNode?> DecompileFunctionAsync(string name)
        => Task.Run(() => DecompileFunction(name));

    public IReadOnlyList<FunctionNode> DecompileAll()
    {
        lock (_decompilationGate)
        {
            if (_module is null)
                return Ast.RootNodes.OfType<FunctionNode>().ToArray();

            var missing = _module.Functions.Where(function => !function.IsExternal
                && Ast.GetFunctionNode(function.Name) is null).ToArray();
            _module.FinishFunctions(missing);
            Ast.RootNodes.AddRange(BuildAnnotatedAst(_module, missing, Ast.RootSyms).RootNodes);

            return _module.Functions.Where(function => !function.IsExternal)
                .Select(function => Ast.GetFunctionNode(function.Name)!).ToArray();
        }
    }

    public IReadOnlyList<string> GetFunctionNames() => _functionNames;

    private void ResolveDataReferences(IEnumerable<AsmInstruction>? instructions = null)
    {
        foreach (var instruction in instructions ?? Asm.Values.SelectMany(items => items))
        {
            foreach (var operand in instruction.Operands)
            {
                var address = operand switch
                {
                    LabelOperand label => label.Address,
                    MemoryOperand { Base: null, Index: null, Segment: null, Displacement: >= 0 } memory
                        => (ulong?)memory.Displacement,
                    _ => null,
                };

                if (address is null)
                    continue;

                var text = BinaryUtils.ResolveString(file, address.Value);

                if (text is null)
                    continue;

                instruction.Comment = $"\"{TextEscaper.StringLiteral(text)}\"";
                break;
            }
        }
    }

}
