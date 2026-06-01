using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Revbro.Core.Elf.Parser;
using Revbro.Core.Llm;
using Revbro.Core.LLM;
using Revbro.ViewModels;
using Revbro.Views;

namespace Revbro.Utils;

public static class WindowUtils
{
    public static void Show(ElfParser parser, string filePath)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
            return;

        var config = new LlmConfig
        {
            BaseUrl = "http://localhost:11434",
            Model = "gemma4:31b-cloud"// "llama3:latest"
        };

        parser.TraversePipeline();
        var decompiler = parser.GetDecompiler();
        decompiler.Run();

        var window = new ReversingWindow
        {
            Title = $"Revbro – {filePath}",
            DataContext = new ReversingViewModel(decompiler, new LlmClient(config))
        };

        window.Show();
    }
}
