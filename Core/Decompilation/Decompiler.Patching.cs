using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using RevZ.Core.AST;
using RevZ.Core.AST.ASTBuilder;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf;
using RevZ.Core.IR;
using RevZ.Core.Utils;

namespace RevZ.Core.Decompilation;

internal sealed record RecompiledFunction(ElfFunction Function, AsmInstruction[] Instructions, FunctionNode? Node, IR.Function Ir);

public partial class Decompiler
{
    internal IReadOnlyList<RecompiledFunction> PrepareInstructionPatch(int fileOffset, byte[] replacement)
    {
        lock (_decompilationGate)
            return PrepareInstructionPatchCore(fileOffset, replacement);
    }

    private IReadOnlyList<RecompiledFunction> PrepareInstructionPatchCore(int fileOffset, byte[] replacement)
    {
        var affected = Asm.Keys.Where(function =>
        {
            var section = File.Sections[function.SectionIndex];
            var offset = section.Header.Offset + function.Address - section.Header.Address;
            return (ulong)fileOffset >= offset && (ulong)fileOffset - offset < function.Size;
        }).ToArray();

        if (affected.Length == 0)
            throw new InvalidOperationException("No loaded function contains this instruction.");

        var result = new List<RecompiledFunction>();
        foreach (var function in affected)
        {
            var section = File.Sections[function.SectionIndex];
            var offset = checked((int)(function.Address - section.Header.Address));
            var bytes = section.Data.AsSpan(offset, checked((int)function.Size)).ToArray();
            var relativeOffset = checked(fileOffset - (int)section.Header.Offset - offset);

            if (replacement.Length > bytes.Length - relativeOffset)
                throw new InvalidOperationException("The patch crosses a function boundary.");

            replacement.CopyTo(bytes, relativeOffset);

            using var decoder = CapstoneDisassembler.CreateX86Disassembler(
                File.Architecture == ElfArch.x64 ? X86DisassembleMode.Bit64 : X86DisassembleMode.Bit32);
            decoder.EnableInstructionDetails = true;
            decoder.DisassembleSyntax = DisassembleSyntax.Intel;
            var native = decoder.Disassemble(bytes, unchecked((long)function.Address));
            var assembly = native.Select(x86.AsmInstruction.Translate).ToArray();
            var noReturnTargets = File.Functions.Where(item => CallTargetResolver.IsNoReturnFunction(item.Name))
                .Select(item => item.Address).ToHashSet();
            var ir = new X86IrBuilder((byte)(File.Is64Bit ? 8 : 4), cpuProfile: _cpuProfile,
                noReturnTargets: noReturnTargets, hasReturnAddress: function.Address != File.EntryPoint)
                .Build(function.Name, native);
            var previous = Ast.GetFunctionNode(function.Name);

            var module = new Module(CallingConventions.Conventions)
            {
                ResolveString = address => BinaryUtils.ResolveString(File, address)
            };
            module.Add(ir);
            var targets = ir.Blocks.SelectMany(block => block.Instructions).Select(item => item.Item1)
                .OfType<Call>().Select(call => call.Target switch
                {
                    TargetAbsolute { Value: Const value } => (ulong?)value.Immediate,
                    TargetMemAddress { Address: Const value } => (ulong?)value.Immediate,
                    _ => null
                }).OfType<ulong>().ToHashSet();
            foreach (var callee in File.Functions.Where(item => item.Address != function.Address && targets.Contains(item.Address)))
            {
                var node = Ast.GetFunctionNode(callee.Name);
                var signature = _module?.Functions.FirstOrDefault(item => item.Name == callee.Name);

                if (node is null && signature is null)
                    continue;

                module.Add(new IR.Function(callee.Name, callee.Address)
                {
                    IsExternal = true,
                    HasSignature = true,
                    Parameters = node?.Parameters ?? signature!.Parameters,
                    ReturnType = node?.Symbol.Type ?? signature!.ReturnType,
                    CallConv = node?.CallConv ?? signature!.CallConv
                });
            }

            _callTargetResolver.Resolve(module, assembly);
            ResolveDataReferences(assembly);
            module.FinishIr();

            if (previous is not null && previous.CallConv == ir.CallConv)
                ir.Parameters = ir.Parameters.Select((parameter, index) =>
                    (parameter.Item1, index < previous.Parameters.Length ? previous.Parameters[index].Item2 : parameter.Item2))
                    .ToImmutableArray();

            var symbols = new SymbolTable(null);
            foreach (var node in Ast.RootNodes.OfType<FunctionNode>().Where(node => node.Symbol.Name != function.Name))
                symbols.Add(node.Symbol);
            var rebuilt = new AstBuilder(module, address => BinaryUtils.ResolveString(File, address), symbols).Build();
            result.Add(new RecompiledFunction(function, assembly, rebuilt.GetFunctionNode(function.Name), ir));
        }
        return result;
    }

    internal void CommitInstructionPatch(int fileOffset, byte[] replacement, IReadOnlyList<RecompiledFunction> functions)
    {
        lock (_decompilationGate)
            CommitInstructionPatchCore(fileOffset, replacement, functions);
    }

    private void CommitInstructionPatchCore(int fileOffset, byte[] replacement, IReadOnlyList<RecompiledFunction> functions)
    {
        if (functions.Any(item => !Asm.ContainsKey(item.Function)))
            throw new InvalidOperationException("The function changed while the patch was being prepared. Try again.");

        foreach (var section in File.Sections.Where(section => section.Header.Type != 8))
        {
            if ((ulong)fileOffset < section.Header.Offset)
                continue;

            var offset = (ulong)fileOffset - section.Header.Offset;

            if (offset <= (ulong)section.Data.Length && (ulong)replacement.Length <= (ulong)section.Data.Length - offset)
                replacement.CopyTo(section.Data, (int)offset);
        }
        foreach (var item in functions)
        {
            Asm[item.Function] = item.Instructions;
            _irFunctions[item.Function.Name] = item.Ir;

            if (item.Node is null)
                continue;

            var index = Ast.RootNodes.FindIndex(node => node is FunctionNode function && function.Symbol.Name == item.Function.Name);

            if (index >= 0)
                Ast.RootNodes[index] = item.Node;
            else
                Ast.RootNodes.Add(item.Node);

            if (_module?.Functions.FirstOrDefault(function => function.Name == item.Function.Name) is { } signature)
            {
                signature.Parameters = item.Node.Parameters;
                signature.ReturnType = item.Node.Symbol.Type;
                signature.CallConv = item.Node.CallConv;
            }
        }
    }
}
