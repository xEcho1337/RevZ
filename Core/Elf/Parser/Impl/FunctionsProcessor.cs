using System;
using System.IO;
using System.Linq;
using Disassembler.Core.Elf.Symbol;

namespace Disassembler.Core.Elf.Parser.Impl;

public class FunctionsProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        var symbolMap = file.Symbols
            .Where(s => !string.IsNullOrEmpty(s.Name))
            .Where(s => s.Type == ElfSymbolType.Function)
            .GroupBy(s => s.Entry.Address)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var inst in file.Instructions)
        {
            if (symbolMap.TryGetValue(inst.Address, out var symbol))
            {
                file.Functions.Add(new ElfFunction(symbol.Name, symbol.Entry.Address));
            }
        }
    }
}
