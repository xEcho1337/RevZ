using System.Collections.Generic;
using Disassembler.Core.Decompilation.Model;
using Disassembler.Core.Elf;
using Disassembler.Core.Utils;

namespace Disassembler.Core.Decompilation.Simulator;

public class DataResolver(ElfFile elf)
{
    public SymbolicValue ResolveAddress(ulong address)
    {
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

    private string? TryReadStringAt(ulong address)
    {
        // Find the section that contains this virtual address
        var section = elf.Sections.Find(s => 
            address >= s.Header.Address && 
            address < s.Header.Address + s.Header.Size);

        if (section == null) return null;

        var offset = (uint)(address - section.Header.Address);
        
        // basic heuristic: only check sections likely to have strings
        if (section.Name != ".rodata" && section.Name != ".data") return null;
        
        return BinaryUtils.ReadNullTerminatedString(section.Data, offset);
    }
}