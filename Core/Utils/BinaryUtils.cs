using System;
using System.Globalization;
using System.Linq;
using System.Text;
using RevZ.Core.Elf;
using static System.Text.Rune;

namespace RevZ.Core.Utils;

public static class BinaryUtils
{
    public static bool IsPrintable(char c)
    {
        if (!TryCreate(c, out var rune)) return false; 

        var cat = CharUnicodeInfo.GetUnicodeCategory(rune.Value);

        return cat != UnicodeCategory.Control &&
               cat != UnicodeCategory.Format &&
               cat != UnicodeCategory.Surrogate &&
               cat != UnicodeCategory.OtherNotAssigned;
    }
    
    public static bool TryReadString(byte[] data, uint offset, out string text)
    {
        if (offset >= data.Length) {
            text = string.Empty;
            return false;
        }

        var res = ReadNullTerminatedString(data, offset);
        var len = res.Length;
        
        if (len == 0)
        {
            text = string.Empty;
            return false;
        }

        var printable = res.Count(IsPrintable);
        var percentage = (double) printable / len;
        
        if (percentage < 9.0 / 10.0)
        {
            text = string.Empty;
            return false;
        }

        text = res;
        return true;
    }
    
    public static string? ResolveString(ElfFile file, ulong address)
    {
        var section = file.Sections.Find(s => 
            address >= s.Header.Address && 
            address < s.Header.Address + s.Header.Size);

        if (section == null) return null;

        var offset = (uint)(address - section.Header.Address);
        
        // Sections such as `.rodata.str1.1` also hold strings.
        if (!section.Name.StartsWith(".rodata", StringComparison.Ordinal)
            && !section.Name.StartsWith(".data", StringComparison.Ordinal))
        {
            return null;
        }
        
        return ReadNullTerminatedString(section.Data, offset);
    }

    public static string ReadNullTerminatedString(byte[] data, uint offset)
    {
        var i = (int)offset;
        var start = i;

        while (i < data.Length && data[i] != 0)
            i++;

        return Encoding.UTF8.GetString(data, start, i - start);
    }
}
