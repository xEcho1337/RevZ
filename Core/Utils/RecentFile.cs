using System.IO;
using RevZ.Core.Elf.Parser;

namespace RevZ.Core.Utils;

public class RecentFile(string path, ElfParser? parser = null)
{
    private ElfParser? _parser = parser;

    public string Name { get; } = System.IO.Path.GetFileName(path);
    public string Path { get; } = path;
    public ElfParser Parser => _parser ??= new ElfParser(Path);
    public bool HasParser => _parser != null;

    public ElfParser ReloadParser() => _parser = new ElfParser(Path);
}
