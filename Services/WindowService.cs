using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Disassembler.Core;
using Disassembler.Core.Elf;
using Disassembler.ViewModels;
using Disassembler.Views;

namespace Disassembler.Services;

public static class WindowService
{
    public static void Show(ElfFile? file, string filePath)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        if (file == null)
        {
            DialogService.ShowErrorAsync("Invalid file", "The chosen file is not valid");
            return;
        }

        var window = new ReversingWindow
        {
            Title = $"revbrrr – {filePath}",
            DataContext = new ReversingViewModel(file)
        };

        if (desktop.MainWindow is not null)
        {
            window.Show(desktop.MainWindow);
            return;
        }

        window.Show();
    }
}
