using Revbro.Core.Elf;
using Revbro.Utils;

namespace Revbro.Core.Utils;

public class RecentFile(string path, ElfFile file)
{
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public string Path { get; } = path;
    public ElfFile File { get; } = file;

    public void Show()
    {
        WindowUtils.Show(File, Path);
    }
}
