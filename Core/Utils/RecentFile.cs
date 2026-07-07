using Revbro.Core.Elf.Parser;

namespace Revbro.Core.Utils;

public class RecentFile(string path, ElfParser parser)
{
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public string Path { get; } = path;
    public ElfParser Parser { get; } = parser;
}
