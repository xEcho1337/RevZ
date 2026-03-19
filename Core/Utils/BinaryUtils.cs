using System.IO;
using System.Text;

namespace Disassembler.Core.Utils;

public class BinaryUtils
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

    public static string ReadNullTerminatedString(byte[] data, uint offset)
    {
        var i = (int)offset;
        var start = i;

        while (i < data.Length && data[i] != 0)
            i++;

        return Encoding.ASCII.GetString(data, start, i - start);
    }
}