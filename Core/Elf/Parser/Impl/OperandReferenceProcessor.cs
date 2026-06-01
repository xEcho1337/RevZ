using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Revbro.Core.Elf.Section;
using Revbro.Core.Utils;

namespace Revbro.Core.Elf.Parser.Impl;

public class OperandReferenceProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        /*
        if (file.Instructions.Count == 0)
            return;

        var symbolMap = file.Symbols
            .Where(s => !string.IsNullOrWhiteSpace(s.Name))
            .GroupBy(s => s.Entry.Address)
            .ToDictionary(g => g.Key, g => g.First().Name);

        var dataSections = file.Sections
            .Where(s => s.Header.Address != 0 && s.Header.Size != 0)
            .Where(s => (s.Header.Flags & 0x4) == 0) // non-exec
            .ToList();
        
        foreach (var func in file.Functions)
        {
            // in case the binary is stripped
            symbolMap.TryAdd(func.Address, func.Name);
        }

        foreach (var instruction in file.Instructions)
        {
            var referencedAddresses = new HashSet<ulong>();
            
            foreach (var operand in instruction.Operands)
            {
                switch (operand)
                {
                    case ImmediateOperand imm:
                    {
                        if (imm.Value <= 0) break;

                        var address = (ulong)imm.Value;
                        if (TryResolveReference(address, symbolMap, file.Relocations, dataSections, out var name))
                        {
                            imm.ReferenceName = name;
                            referencedAddresses.Add(address);
                        }

                        break;
                    }
                    case LabelOperand label:
                    {
                        if (TryResolveReference(label.Address, symbolMap, file.Relocations, dataSections, out var name))
                        {
                            label.ReferenceName = name;
                            referencedAddresses.Add(label.Address);
                        }

                        break;
                    }
                    case MemoryOperand mem:
                    {
                        if (mem.Base != null || mem.Index != null) break;
                        if (mem.Displacement <= 0) break;

                        var address = (ulong)mem.Displacement;
                        if (TryResolveReference(address, symbolMap, file.Relocations, dataSections, out var name))
                        {
                            mem.ReferenceName = name;
                            referencedAddresses.Add(address);
                        }

                        break;
                    }
                }
            }

            if (referencedAddresses.Count == 0) continue;

            var refComment = string.Join(", ", referencedAddresses.OrderBy(a => a).Select(a => $"0x{a:X}"));
            AppendComment(instruction, refComment);
        }
        */
    }

    /*
    private static bool TryResolveReference(
        ulong address,
        Dictionary<ulong, string> symbolMap,
        Dictionary<ulong, string> relocationMap,
        List<ElfSection> dataSections,
        out string name
    )
    {
        if (symbolMap.TryGetValue(address, out name)) return true;
        if (relocationMap.TryGetValue(address, out name)) return true;
        if (TryResolveDataReference(address, dataSections, out name)) return true;

        name = string.Empty;
        return false;
    }

    private static bool TryResolveDataReference(ulong address, List<ElfSection> sections, out string name)
    {
        foreach (var section in sections)
        {
            var start = section.Header.Address;
            var end = start + section.Header.Size;
            if (address < start || address >= end) continue;

            var offset = address - start;
            if (offset >= (ulong)section.Data.Length) break;

            if (BinaryUtils.TryReadString(section.Data, (uint) offset, out var text))
            {
                name = $"\"{text}\"";
                return true;
            }

            name = $"data_0x{address:X}";
            return true;
        }

        name = string.Empty;
        return false;
    }

    private static void AppendComment(Instruction instruction, string comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) return;

        if (string.IsNullOrWhiteSpace(instruction.Comment))
        {
            instruction.Comment = comment;
            return;
        }

        if (instruction.Comment!.Contains(comment, StringComparison.Ordinal))
            return;

        instruction.Comment = $"{instruction.Comment} | {comment}";
    }
    */
}
