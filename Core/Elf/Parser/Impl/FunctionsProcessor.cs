using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Revbro.Core.Elf.Symbol;

namespace Revbro.Core.Elf.Parser.Impl;

public class FunctionsProcessor : IProcessor
{
    public void Process(ElfFile file, BinaryReader reader)
    {
        var relocationMap = file.Relocations; 
        var discoveredFunctions = new Dictionary<ulong, ElfFunction>();
        var symbols = file.Symbols
            .Where(s => !string.IsNullOrEmpty(s.Name) && s.Type == ElfSymbolType.Function);

        foreach (var sym in symbols)
        {
            if (discoveredFunctions.ContainsKey(sym.Entry.Address)) continue;
            
            var func = new ElfFunction(sym.Name, sym.Entry.Address, sym.Entry.Section);
            discoveredFunctions[sym.Entry.Address] = func;
        }

        /*foreach (var inst in file.Instructions)
        {
            switch (inst.Mnemonic)
            {
                case "call" when inst.Operands.Count > 0:
                {
                    var targetAddr = GetOperandAddress(inst.Operands[0]);
                    if (targetAddr != 0 && !discoveredFunctions.ContainsKey(targetAddr))
                    {
                        discoveredFunctions[targetAddr] = new ElfFunction($"FUNC_{targetAddr:X}", targetAddr);
                    }

                    break;
                }
                // endbr64 = start of function
                case "endbr64" when !discoveredFunctions.ContainsKey(inst.Address):
                    discoveredFunctions[inst.Address] = new ElfFunction($"FUNC_{inst.Address:X}", inst.Address);
                    break;
            }
        }

        // PLT name resolution (ex: FUNC_10B0 -> puts)
        foreach (var inst in file.Instructions)
        {
            if (inst is not { Mnemonic: "jmp", Operands.Count: > 0 }) continue;
            
            var targetJump = GetOperandAddress(inst.Operands[0]);

            if (!relocationMap.TryGetValue(targetJump, out var realName)) continue;
            
            var parentFunc = discoveredFunctions.Values
                .OrderByDescending(f => f.Address)
                .FirstOrDefault(f => f.Address <= inst.Address);

            if (parentFunc != null && parentFunc.Name.StartsWith("FUNC_"))
            {
                parentFunc.Name = realName; // rename
            }
        }
        */

        file.Functions.Clear();
        foreach (var func in discoveredFunctions.Values.OrderBy(f => f.Address))
        {
            file.Functions.Add(func);
        }
    }

    private ulong GetOperandAddress(object operand)
    {
        return operand switch
        {
            ImmediateOperand imm => (ulong)imm.Value,
            LabelOperand lbl => lbl.Address,
            MemoryOperand mem => (ulong)mem.Displacement, // Per JMP [0x3FB0]
            _ => 0
        };
    }
}
