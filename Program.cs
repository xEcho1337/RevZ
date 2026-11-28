using Avalonia;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia.X11;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RevZ.Core.AI.MCP;
using RevZ.Core;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf;
using RevZ.Core.Elf.Parser;

#pragma warning disable AVALONIA_X11_CSD

namespace RevZ;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        var argList = new List<string>(args);
        switch (args.Length)
        {
            case >= 3 when args[0] == "--mcp" && args[1] == "--binary":
                RunMcpAsync(args).GetAwaiter().GetResult();
                return;
            case >= 2 when args[0] == "--cli":
            {
                var path = args[1];
                var invertConditionals = args.Skip(2).Contains("--invert-ifs");
                var printDisassembly = args.Skip(2).Contains("--disasm");
                var cpuProfile = ParseCpuProfile(args.Skip(2).ToArray());
                Console.WriteLine("Parsing elf...");
                var parser = new ElfParser(path);
                var stopwatch = new Stopwatch();
                stopwatch.Start();
                parser.TraversePipeline();
                stopwatch.Stop();

                Console.WriteLine($"Traversed pipeline in {stopwatch.Elapsed.TotalSeconds:F3}s");
                
                var decompiler = parser.CreateDecompiler(cpuProfile);

                Console.WriteLine("Starting decompiler...");
                stopwatch.Reset();
                stopwatch.Start();
                
                decompiler.Run();
                stopwatch.Stop();
                Console.WriteLine($"Decompiled in {stopwatch.Elapsed.TotalSeconds:F3}s");

                if (printDisassembly)
                    PrintDisassembly(decompiler);
                
                var types = decompiler.File.Architecture == ElfArch.x64
                    ? CTypes.IntTypesX64
                    : CTypes.IntTypesX86;
                foreach (var function in decompiler.Ast.RootNodes.OfType<RevZ.Core.AST.FunctionNode>())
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
            default:
                try
                {
                    BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
                }
                finally
                {
                    // The UI dispatcher has stopped; dispose the host without
                    // capturing Avalonia's synchronization context.
                    Task.Run(McpHttpServer.StopAsync).GetAwaiter().GetResult();
                }
                break;
        }
    }

    private static void PrintDisassembly(Decompiler decompiler)
    {
        Console.WriteLine("\n===== DISASSEMBLY =====");

        foreach (var (function, instructions) in decompiler.Asm
                     .OrderBy(entry => entry.Key.Address))
        {
            Console.WriteLine($"\n{function.Name}:");
            foreach (var instruction in instructions)
            {
                var operands = string.Join(", ", instruction.Operands.Select(operand => operand switch
                {
                    RegisterOperand register => register.Formatted,
                    ImmediateOperand immediate => immediate.Formatted,
                    MemoryOperand memory => memory.Formatted,
                    LabelOperand label => label.Formatted,
                    _ => operand.ToString() ?? string.Empty,
                }));
                var suffix = string.IsNullOrWhiteSpace(instruction.Comment)
                    ? string.Empty
                    : $" ; {instruction.Comment}";
                Console.WriteLine($"  0x{instruction.Address:X8}  {instruction.Mnemonic,-8} {operands}{suffix}");
            }
        }

        Console.WriteLine("===== END DISASSEMBLY =====\n");
    }

    private static X86CpuProfile ParseCpuProfile(string[] options)
    {
        for (var index = 0; index < options.Length; index++)
        {
            var option = options[index];
            var value = option.StartsWith("--cpu-profile=", StringComparison.Ordinal)
                ? option["--cpu-profile=".Length..]
                : option == "--cpu-profile" && index + 1 < options.Length
                    ? options[++index]
                    : null;

            if (value == null)
                continue;

            return value.ToLowerInvariant() switch
            {
                "ryzen" or "ryzen-zen4" or "zen4" => X86CpuProfile.RyzenZen4,
                "architectural" or "unknown" => X86CpuProfile.Architectural,
                _ => throw new ArgumentException(
                    $"Unknown CPU profile '{value}'. Use 'ryzen-zen4' or 'architectural'.")
            };
        }

        return X86CpuProfile.RyzenZen4;
    }
    
    private static async Task RunMcpAsync(string[] args)
    {
        // stdout is the MCP stdio transport. Redirect preprocessing logs to stderr
        // so they cannot corrupt the JSON-RPC stream seen by the MCP client.
        var protocolOutput = Console.Out;
        Console.SetOut(Console.Error);
        Decompiler decompiler;
        try
        {
            var parser = new ElfParser(args[2]);
            parser.TraversePipeline();
            decompiler = parser.CreateDecompiler();
            decompiler.Run();
        }
        finally
        {
            Console.SetOut(protocolOutput);
        }

        RevZTools.SetDecompiler(decompiler);

        var host = Host.CreateApplicationBuilder(args);
        
        host.Logging.ClearProviders();
        host.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        host.Services.AddMcpServer()
            .WithStdioServerTransport()
            .WithTools<RevZTools>();
        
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
