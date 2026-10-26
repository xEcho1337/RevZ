using Avalonia;
using System;
using Avalonia.X11;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Revbro.Core.AI.MCP;
using Revbro.Core.Decompilation;
using Revbro.Core.Decompilation.x86;
using Revbro.Core.Elf;
using Revbro.Core.Elf.Parser;

#pragma warning disable AVALONIA_X11_CSD

namespace Revbro;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--mcp" && args[1] == "--binary")
        {
            RunMcpAsync(args).GetAwaiter().GetResult();
            return;
        }

        if (args.Length >= 2 && args[0] == "--cli")
        {
            var path = args[1];
            var invertConditionals = args.Skip(2).Contains("--invert-ifs");
            var parser = new ElfParser(path);
            parser.TraversePipeline();
            var decompiler = parser.GetDecompiler();
            decompiler.Run();
            var types = decompiler.File.Architecture == ElfArch.x64
                ? CTypes.IntTypesX64
                : CTypes.IntTypesX86;
            foreach (var function in decompiler.Ast.RootNodes.OfType<Revbro.Core.AST.Function>())
            {
                var builder = new SourceCodeBuilder
                {
                    Settings = new SourceCodeBuilderSettings { InvertConditionals = invertConditionals },
                    CIntTypes = types
                };
                Console.WriteLine(builder.Build(function));
            }
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }
    
    private static async Task RunMcpAsync(string[] args)
    {
        var parser = new ElfParser(args[2]);
        parser.TraversePipeline();
        var decompiler = parser.GetDecompiler();
        decompiler.Run();
        RevbroTools.SetDecompiler(decompiler);

        var host = Host.CreateApplicationBuilder(args);
        host.Logging.ClearProviders();
        host.Logging.AddConsole(options =>
            options.LogToStandardErrorThreshold = Microsoft.Extensions.Logging.LogLevel.Trace);
        host.Services.AddMcpServer()
            .WithStdioServerTransport()
            .WithTools<RevbroTools>();
        await host.Build().RunAsync();
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions
            {
                EnableDrawnDecorations = true
            })
            .WithInterFont()
            .LogToTrace();
}
