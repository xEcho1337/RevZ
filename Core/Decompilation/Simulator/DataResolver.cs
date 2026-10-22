using System;
using System.Collections.Generic;
using Revbro.Core.Decompilation.Model;
using Revbro.Core.Utils;
using Revbro.Core.Elf;

namespace Revbro.Core.Decompilation.Simulator;

public class DataResolver(ElfFile elf)
{
    public SymbolicValue ReadValueAt(ulong address, int sizeInBytes)
    {
        if (elf.Relocations.TryGetValue(address, out var symbolName))
        {
            return SymbolicValue.Global(symbolName, address);
        }

        var rawData = ReadBytes(address, sizeInBytes);
        
        if (rawData != null)
        {
            ulong numericVal = 0;
            for (var i = 0; i < rawData.Length; i++)
                numericVal |= (ulong) rawData[i] << (8 * i);

            return SymbolicValue.Constant(numericVal);
        }

        return new SymbolicValue($"data_{address:X}");
    }
    
    private byte[]? ReadBytes(ulong address, int size)
    {
        var section = elf.Sections.Find(s => 
            address >= s.Header.Address && 
            address < s.Header.Address + s.Header.Size);

        if (section == null) return null;

        var offset = (int)(address - section.Header.Address);
    
        if (offset + size > section.Data.Length) return null;

        var result = new byte[size];
        Array.Copy(section.Data, offset, result, 0, size);
        return result;
    }
    
    public SymbolicValue ResolveAddress(ulong address)
    {
        if (elf.Relocations.TryGetValue(address, out var symbol))
        {
            return SymbolicValue.Global(symbol, address);
        }
        
        // check symbols (functions/globals)
        var name = TryGetSymbolName(address);
        if (name != null) return SymbolicValue.Global(name, address);

        // check for strings in data sections (.rodata, .data, etc.)
        var s = TryReadStringAt(address);
        return s != null ? SymbolicValue.String(s) : SymbolicValue.Constant(address);
    }

    private string? TryGetSymbolName(ulong address)
    {
        // check standard symbols
        var sym = elf.Symbols.Find(s => s.Entry.Address == address);
        if (sym != null && !string.IsNullOrEmpty(sym.Name)) return sym.Name;

        // check relocations (for PLT calls like printf@plt)
        return elf.Relocations.GetValueOrDefault(address);
    }

    public string? ResolveString(ulong address) => TryReadStringAt(address);

    private string? TryReadStringAt(ulong address)
    {
        // find the section that contains this virtual address
        var section = elf.Sections.Find(s => 
            address >= s.Header.Address && 
            address < s.Header.Address + s.Header.Size);

        if (section == null) return null;

        var offset = (uint)(address - section.Header.Address);
        
        // basic heuristic: only check sections likely to have strings.
        // Compilers may merge string literals into sections such as
        // `.rodata.str1.1`, so match the whole `.rodata`/`.data` family.
        if (!section.Name.StartsWith(".rodata", StringComparison.Ordinal)
            && !section.Name.StartsWith(".data", StringComparison.Ordinal))
        {
            return null;
        }
        
        return BinaryUtils.ReadNullTerminatedString(section.Data, offset);
    }
}