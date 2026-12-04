using System;
using System.Collections.Generic;
using System.Linq;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using RevZ.Core.Elf;

namespace RevZ.Core.Decompilation;

internal static class FunctionDiscovery
{
    public static void EnsureFunctions(ElfFile file, Func<ulong, string> getFunctionName)
    {
        const ulong executable = 0x4;
        var hasDefinedFunctions = file.Symbols.Any(symbol =>
            !string.IsNullOrWhiteSpace(symbol.Name)
            && symbol.CheckIsFunction()
            && symbol.Entry.Section < file.SectionHeaders.Count
            && (file.SectionHeaders[symbol.Entry.Section].Flags & executable) != 0);

        if (hasDefinedFunctions || file.Architecture is not (ElfArch.x86 or ElfArch.x64))
            return;

        using var disassembler = CapstoneDisassembler.CreateX86Disassembler(
            file.Architecture == ElfArch.x64 ? X86DisassembleMode.Bit64 : X86DisassembleMode.Bit32);
        disassembler.EnableInstructionDetails = true;
        // Function discovery must continue past data or undecodable bytes in executable sections.
        disassembler.EnableSkipDataMode = true;

        var inferred = new List<(ulong Address, int SectionIndex)>();

        if (file.EntryPoint != 0)
        {
            foreach (var (section, sectionIndex) in file.Sections.Select((section, index) => (section, index)))
            {
                if ((section.Header.Flags & executable) == 0
                    || file.EntryPoint < section.Header.Address
                    || file.EntryPoint >= section.Header.Address + (ulong)section.Data.Length)
                    continue;

                inferred.Add((file.EntryPoint, sectionIndex));
                break;
            }
        }

        foreach (var (section, sectionIndex) in file.Sections.Select((section, index) => (section, index)))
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
                var section = file.Sections[group.Key];
                var addresses = group.Select(item => item.Address).OrderBy(address => address).ToArray();
                return addresses.Select((address, index) =>
                {
                    var end = index + 1 < addresses.Length
                        ? addresses[index + 1]
                        : section.Header.Address + (ulong)section.Data.Length;

                    var funcName = getFunctionName(address);
                    return new ElfFunction(funcName, address, group.Key, end - address);
                });
            })
            .OrderBy(function => function.Address)
            .ToArray();

        file.SetFunctions(functions);
    }
}
