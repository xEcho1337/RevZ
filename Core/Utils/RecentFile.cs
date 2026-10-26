using RevZ.Core.Elf.Parser;

namespace RevZ.Core.Utils;

public class RecentFile(string path, ElfParser parser)
{
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public string Path { get; } = path;
    public ElfParser Parser { get; } = parser;
}
