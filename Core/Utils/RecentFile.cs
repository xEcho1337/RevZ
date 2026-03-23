using Revbrrr.Core.Elf;
using Revbrrr.Services;

namespace Revbrrr.Core.Utils;

public class RecentFile(string path, ElfFile file)
{
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public string Path { get; } = path;
    public ElfFile File { get; } = file;

    public void Show()
    {
        WindowService.Show(File, Path);
    }
}
