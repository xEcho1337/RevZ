using Revbro.Core.Elf.Parser;
using Revbro.Utils;

namespace Revbro.Core.Utils;

public class RecentFile(string path, ElfParser parser)
{
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public string Path { get; } = path;
    public ElfParser Parser { get; } = parser;

    public void Show()
    {
        WindowUtils.Show(Parser, Path);
    }
}
