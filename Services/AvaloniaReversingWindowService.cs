using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Disassembler.Core;
using Disassembler.ViewModels;
using Disassembler.Views;

namespace Disassembler.Services;

public static class AvaloniaReversingWindowService
{
    public static void Show(ElfFile file, string filePath)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        var window = new ReversingWindow
        {
            Title = $"Reversing – {filePath}",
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
