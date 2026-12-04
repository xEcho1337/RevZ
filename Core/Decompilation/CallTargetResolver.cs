using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using RevZ.Core.Elf;
using RevZ.Core.IR;

namespace RevZ.Core.Decompilation;

internal sealed class CallTargetResolver(ElfFile file)
{
    private readonly CFunctionSignatureParser _signatureParser = new(file.Architecture);

    public void Resolve(Module mod, IEnumerable<AsmInstruction> instructions)
    {
        var names = new Dictionary<ulong, string>();
        var externalSignatures = file.GotFunctions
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

        foreach (var function in file.Functions)
            names.TryAdd(function.Address, function.Name);

        foreach (var (address, name) in file.Relocations)
            names.TryAdd(address, name);

        foreach (var function in file.GotFunctions)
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

        foreach (var instruction in instructions)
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

    public static bool IsNoReturnFunction(string name)
        => name is "__stack_chk_fail" or "abort" or "exit" or "_exit" or "__assert_fail";

    private bool IsPltFunction(ulong address)
    {
        var function = file.Functions.FirstOrDefault(candidate => candidate.Address == address);

        if (function is null || function.SectionIndex >= file.Sections.Count)
            return false;

        var sectionName = file.Sections[function.SectionIndex].Name;
        return sectionName is ".plt" or ".plt.sec";
    }

    private void ConfigureExternalFunction(IR.Function function, string? signature)
    {
        if (signature is null || !_signatureParser.TryParse(signature, out var returnType, out var parameters, out var variadic))
            return;

        ConfigureFunctionSignature(function, returnType, parameters, variadic, true);
    }

    private void ConfigureFunctionSignature(IR.Function function, string signature, bool external)
    {
        if (!_signatureParser.TryParse(signature, out var returnType, out var parameters, out var variadic))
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
}
