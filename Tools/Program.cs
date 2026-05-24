using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System;

namespace Tools;

public static class Program
{
    private static readonly Dictionary<string, ITool> TOOLS = new()
    {
        ["syscall_table_generator"] = new SyscallTableGenerator(),
    };

    [DoesNotReturn]
    private static void Usage()
    {
        Console.Error.WriteLine($"Usage: {Environment.ProcessPath} <TOOL>\nTools:");
        foreach (var tool in TOOLS)
            Console.Error.WriteLine($"  {tool.Key}");

        Environment.Exit(1);
    }

    [DoesNotReturn]
    public static void Panic(string msg)
    {
        Console.Error.WriteLine("Error: " + msg);
        Environment.Exit(1);
    }
    public static void Main(string[] args)
    {
        if (args.Length == 0)
            Usage();

        var tool = TOOLS[args[0]];
        if (tool == null)
        {
            Console.Error.WriteLine($"Error: unknown tool {args[0]}");
            Usage();
        }

        if (args.Length < tool.MinArgumentsNeeded())
            tool.Usage(args[0]);

        tool.Run(args);
    }
}
