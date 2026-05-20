using Revbrrr.Core.Elf;
using Revbrrr.Utils;

namespace Revbrrr.Core.Utils;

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
