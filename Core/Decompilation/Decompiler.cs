using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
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
                    mod = new Module(CallingConventions.Conventions);

                    var disassemblyMode = File.Architecture == ElfArch.x64 ? X86DisassembleMode.Bit64 : X86DisassembleMode.Bit32;
                    var pointerSize = (byte)(File.Architecture == ElfArch.x64 ? 8 : 4);
                    using var disassembler = CapstoneDisassembler.CreateX86Disassembler(disassemblyMode);

                    disassembler.EnableInstructionDetails = true;
                    disassembler.DisassembleSyntax = DisassembleSyntax.Intel;

                    EnsureFunctionsForStrippedBinary();
                    var functions = File.Functions.OrderBy(f => f.Address).ToArray();
                    var noReturnTargets = functions
                        .Where(function => IsNoReturnFunction(function.Name))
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
                            noReturnTargets: noReturnTargets).Build(func.Name, instructions));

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
        ResolveCallTargets(mod);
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

    private void EnsureFunctionsForStrippedBinary()
    {
        const ulong executable = 0x4;
        var hasDefinedFunctions = File.Symbols.Any(symbol =>
            !string.IsNullOrWhiteSpace(symbol.Name)
            && symbol.CheckIsFunction()
            && symbol.Entry.Section < File.SectionHeaders.Count
            && (File.SectionHeaders[symbol.Entry.Section].Flags & executable) != 0);

        if (hasDefinedFunctions || File.Architecture is not (ElfArch.x86 or ElfArch.x64))
            return;

        using var disassembler = CapstoneDisassembler.CreateX86Disassembler(
            File.Architecture == ElfArch.x64 ? X86DisassembleMode.Bit64 : X86DisassembleMode.Bit32);
        disassembler.EnableInstructionDetails = true;
        // Function discovery must continue past data or undecodable bytes in executable sections.
        disassembler.EnableSkipDataMode = true;

        var inferred = new List<(ulong Address, int SectionIndex)>();

        if (File.EntryPoint != 0)
        {
            foreach (var (section, sectionIndex) in File.Sections.Select((section, index) => (section, index)))
            {
                if ((section.Header.Flags & executable) == 0
                    || File.EntryPoint < section.Header.Address
                    || File.EntryPoint >= section.Header.Address + (ulong)section.Data.Length)
                    continue;

                inferred.Add((File.EntryPoint, sectionIndex));
                break;
            }
        }

        foreach (var (section, sectionIndex) in File.Sections.Select((section, index) => (section, index)))
        {
            if ((section.Header.Flags & executable) == 0 || section.Data.Length == 0)
                continue;

            var instructions = disassembler.Disassemble(section.Data, (long)section.Header.Address);
            foreach (var instruction in instructions)
            {
                if (string.Equals(instruction.Mnemonic, "endbr64", StringComparison.OrdinalIgnoreCase))
                    inferred.Add(((ulong)instruction.Address, sectionIndex));

                if (!string.Equals(instruction.Mnemonic, "call", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var operand in instruction.Details.Operands)
                {
                    if (operand.Type != X86OperandType.Immediate)
                        continue;

                    var address = (ulong)operand.Immediate;

                    if (address >= section.Header.Address
                        && address < section.Header.Address + (ulong)section.Data.Length)
                        inferred.Add((address, sectionIndex));
                }
            }
        }

        var functions = inferred
            .Distinct()
            .GroupBy(item => item.SectionIndex)
            .SelectMany(group =>
            {
                var section = File.Sections[group.Key];
                var addresses = group.Select(item => item.Address).OrderBy(address => address).ToArray();
                return addresses.Select((address, index) =>
                {
                    var end = index + 1 < addresses.Length
                        ? addresses[index + 1]
                        : section.Header.Address + (ulong)section.Data.Length;

                    var funcName = GetGeneratedFunctionName(
                        address,
                        ConfigManager.CurrentConfig.FunctionNaming.ToLowerInvariant());
                    return new ElfFunction(funcName, address, group.Key, end - address);
                });
            })
            .OrderBy(function => function.Address)
            .ToArray();

        File.SetFunctions(functions);
    }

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

    private void ResolveCallTargets(Module mod, IEnumerable<AsmInstruction>? instructions = null)
    {
        var names = new Dictionary<ulong, string>();
        var externalSignatures = File.GotFunctions
            .GroupBy(function => function.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Signature, StringComparer.Ordinal);
        externalSignatures["memset"] = externalSignatures.GetValueOrDefault("memset")
            ?? "void *memset(void *, int, size_t);";
        externalSignatures["fgets"] = externalSignatures.GetValueOrDefault("fgets")
            ?? "char *fgets(char *, int, FILE *);";
        externalSignatures["__stack_chk_fail"] = externalSignatures.GetValueOrDefault("__stack_chk_fail")
            ?? "void __stack_chk_fail(void);";
        externalSignatures["strcmp"] = externalSignatures.GetValueOrDefault("strcmp")
            ?? "int strcmp(const char *, const char *);";

        foreach (var function in File.Functions)
            names.TryAdd(function.Address, function.Name);

        foreach (var (address, name) in File.Relocations)
            names.TryAdd(address, name);

        foreach (var function in File.GotFunctions)
            names.TryAdd(function.Address, function.Name);

        var externalFunctions = new Dictionary<ulong, IR.Function>();
        foreach (var function in mod.Functions)
        {
            if (IsPltFunction(function.StartAddress))
            {
                function.IsExternal = true;

                if (externalSignatures.TryGetValue(function.Name, out var signature))
                    ConfigureExternalFunction(function, signature);
            }

            externalFunctions[function.StartAddress] = function;
        }

        foreach (var function in mod.Functions.ToArray())
        {
            foreach (var block in function.Blocks)
            {
                foreach (var (instruction, _) in block.Instructions)
                {
                    if (instruction is not Call call)
                        continue;

                    var address = call.Target switch
                    {
                        TargetAbsolute { Value: Const value } => (ulong?)value.Immediate,
                        TargetMemAddress { Address: Const value } => (ulong?)value.Immediate,
                        _ => null,
                    };

                    if (address is null || !names.TryGetValue(address.Value, out var name))
                        continue;

                    if (!externalFunctions.TryGetValue(address.Value, out var external))
                    {
                        external = new IR.Function(name, address.Value) { IsExternal = true };

                        if (externalSignatures.TryGetValue(name, out var signature))
                            ConfigureExternalFunction(external, signature);

                        mod.Add(external);
                        externalFunctions[address.Value] = external;
                    }

                    if (!external.IsExternal
                        && externalSignatures.TryGetValue(name, out var internalSignature)
                        && internalSignature is not null)
                        ConfigureFunctionSignature(external, internalSignature, false);

                    call.FunctionTarget = external;
                }
            }
        }

        foreach (var instruction in instructions ?? Asm.Values.SelectMany(i => i))
        {
            foreach (var operand in instruction.Operands)
            {
                switch (operand)
                {
                    case ImmediateOperand { ReferenceName: null } immediate:

                        if (immediate.Value >= 0 && names.TryGetValue((ulong)immediate.Value, out var name))
                            immediate.ReferenceName = name;

                        break;
                    case LabelOperand { IsMemory: true, ReferenceName: null } memory:

                        if (names.TryGetValue(memory.Address, out var labelName))
                            memory.ReferenceName = labelName;

                        break;
                }
            }
        }
    }

    private static bool IsNoReturnFunction(string name)
        => name is "__stack_chk_fail" or "abort" or "exit" or "_exit" or "__assert_fail";

    private bool IsPltFunction(ulong address)
    {
        var function = File.Functions.FirstOrDefault(candidate => candidate.Address == address);

        if (function is null || function.SectionIndex >= File.Sections.Count)
            return false;

        var sectionName = File.Sections[function.SectionIndex].Name;
        return sectionName is ".plt" or ".plt.sec";
    }

    private void ConfigureExternalFunction(IR.Function function, string? signature)
    {
        if (signature is null || !TryParseExternalSignature(signature, out var returnType, out var parameters, out var variadic))
            return;

        ConfigureFunctionSignature(function, returnType, parameters, variadic, true);
    }

    private void ConfigureFunctionSignature(IR.Function function, string signature, bool external)
    {
        if (!TryParseExternalSignature(signature, out var returnType, out var parameters, out var variadic))
            return;

        ConfigureFunctionSignature(function, returnType, parameters, variadic, external);
    }

    private static void ConfigureFunctionSignature(
        IR.Function function,
        TypeInfo returnType,
        ImmutableArray<(TypeInfo, string)> parameters,
        bool variadic,
        bool external)
    {
        function.IsExternal |= external;
        function.ReturnType = returnType;
        function.Parameters = parameters;
        function.IsVariadic = variadic;
        function.HasSignature = true;
    }

    private bool TryParseExternalSignature(
        string signature,
        out TypeInfo returnType,
        out ImmutableArray<(TypeInfo, string)> parameters,
        out bool variadic)
    {
        returnType = new UnknownType((byte)(File.Architecture == ElfArch.x64 ? 8 : 4));
        parameters = [];
        variadic = false;

        var match = Regex.Match(signature, @"^(?<return>.*?)\b[A-Za-z_]\w*\s*\((?<parameters>.*)\)\s*;?$");

        if (!match.Success)
            return false;

        returnType = ParseCType(match.Groups["return"].Value);
        var parameterText = match.Groups["parameters"].Value.Trim();

        if (parameterText.Length == 0 || parameterText == "void")
            return true;

        var parsed = new List<(TypeInfo, string)>();
        foreach (var rawParameter in parameterText.Split(','))
        {
            var parameter = rawParameter.Trim();

            if (parameter == "...")
            {
                variadic = true;
                continue;
            }

            parsed.Add((ParseCType(parameter), $"param{parsed.Count}"));
        }

        parameters = parsed.ToImmutableArray();
        return true;
    }

    private TypeInfo ParseCType(string text)
    {
        var normalized = Regex.Replace(text, @"\b(const|volatile|restrict|__restrict)\b", "")
            .Replace(" ", string.Empty)
            .Trim();
        var pointer = normalized.Contains('*');
        var baseName = normalized.Replace("*", string.Empty, StringComparison.Ordinal);
        var pointerSize = (byte)(File.Architecture == ElfArch.x64 ? 8 : 4);

        TypeInfo type = baseName switch
        {
            "void" => new VoidType(),
            "char" or "signedchar" => new IntType(true, TypeInfo.Bit8),
            "unsignedchar" => new IntType(false, TypeInfo.Bit8),
            "short" or "signedshort" => new IntType(true, TypeInfo.Bit16),
            "unsignedshort" => new IntType(false, TypeInfo.Bit16),
            "int" or "signed" or "signedint" => new IntType(true, TypeInfo.Bit32),
            "unsigned" or "unsignedint" => new IntType(false, TypeInfo.Bit32),
            "long" or "signedlong" or "longlong" or "signedlonglong"
                => new IntType(true, pointerSize),
            "unsignedlong" or "unsignedlonglong" or "size_t" or "ssize_t" or "ptrdiff_t"
                => new IntType(false, pointerSize),
            _ => new UnknownType(pointerSize),
        };

        return pointer
            ? new PointerType(type is VoidType ? new UnknownType(1) : type, pointerSize)
            : type;
    }
}
