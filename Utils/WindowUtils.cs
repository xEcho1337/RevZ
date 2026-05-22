using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Revbro.Core.Elf;
using Revbro.Core.Llm;
using Revbro.Core.LLM;
using Revbro.ViewModels;
using Revbro.Views;

namespace Revbro.Utils;

public static class WindowUtils
{
    public static void Show(ElfFile? file, string filePath)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        if (file == null)
        {
            DialogUtils.ShowErrorAsync("Invalid file", "The chosen file is not valid");
            return;
        }

        var config = new LlmConfig
        {
            BaseUrl = "http://localhost:11434",
            Model = "gemma4:31b-cloud"// "llama3:latest"
        };
        
        var window = new ReversingWindow
        {
            Title = $"Revbro – {filePath}",
            DataContext = new ReversingViewModel(file, new LlmClient(config))
        };

        window.Show();
    }
}
