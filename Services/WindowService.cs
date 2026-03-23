using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Revbrrr.Core;
using Revbrrr.Core.Elf;
using Revbrrr.Core.LLM;
using Revbrrr.ViewModels;
using Revbrrr.Views;

namespace Revbrrr.Services;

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

        var config = new LlmConfig
        {
            BaseUrl = "http://localhost:11434",
            Model = "llama3:latest"
        };
        
        var window = new ReversingWindow
        {
            Title = $"Revbrrr – {filePath}",
            DataContext = new ReversingViewModel(file, new LlmClient(config))
        };

        window.Show();
    }
}
