using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace Disassembler.Services;

public sealed class AvaloniaFilePickerService : IFilePickerService
{
    public async Task<string?> OpenFileAsync()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return null;
        }

        var owner = desktop.MainWindow;
        if (owner?.StorageProvider is null)
        {
            return null;
        }

        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open file",
            AllowMultiple = false
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
