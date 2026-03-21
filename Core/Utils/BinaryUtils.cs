using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using static System.Text.Rune;

namespace Disassembler.Core.Utils;

public static class BinaryUtils
{
    public static bool IsElf(string path)
    {
        using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read);
        if (fileStream.Length < 4)
        {
            return false;
        }

        using var binaryStream = new BinaryReader(fileStream);

        var magic = binaryStream.ReadBytes(4);
        return magic.Length == 4 && magic[0] == 0x7F && magic[1] == 'E' && magic[2] == 'L' && magic[3] == 'F';
    }
    
    public static bool IsPrintable(char c)
    {
        if (!TryCreate(c, out var rune)) return false; 

        var cat = CharUnicodeInfo.GetUnicodeCategory(rune.Value);

        return cat != UnicodeCategory.Control &&
               cat != UnicodeCategory.Format &&
               cat != UnicodeCategory.Surrogate &&
               cat != UnicodeCategory.OtherNotAssigned;
    }
    
    public static bool TryReadString(byte[] data, uint offset, out string text, out double percentage)
    {
        if (offset >= data.Length) {
            text = string.Empty;
            percentage = 0;
            return false;
        }

        var res = ReadNullTerminatedString(data, offset);
        var len = res.Length;
        if (len == 0)
        {
            text = string.Empty;
            percentage = 0;
            return false;
        }

        var printable = res.Count(IsPrintable);
        
        percentage = (double) printable / len;
        
        if (percentage < 9.0 / 10.0)
        {
            text = string.Empty;
            return false;
        }

        text = res;
        return true;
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
