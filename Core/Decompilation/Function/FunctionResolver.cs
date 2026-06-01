using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Avalonia.Platform;
using Revbro.Core.Decompilation.Model;
using Revbro.Core.Decompilation.Simulator;

namespace Revbro.Core.Decompilation.Function;

public static class FunctionResolver
{
    /*
    private static readonly Dictionary<string, FunctionPrototype> Library = new()
    {
        ["printf"] = new FunctionPrototype
        {
            Name = "printf",
            ReturnType = new DataType(Primitives.Integer, false),
            Arguments = [new DataType(Primitives.Char, true)],
            IsVariadic = true,
            ExtraArgsResolver = ctx => CountFormatSpecifiers(ctx, "rdi")
        },
    };

    public static void ReadSignatures()
    {
        var uri = new Uri("avares://Revbro/Assets/musl-signatures.txt");
        using var stream = AssetLoader.Open(uri);
        using var reader = new StreamReader(stream);

        while (reader.ReadLine() is { } line)
        {
            if (!TryParseSignature(line, out var prototype))
            {
                continue;
            }

            if (Library.TryGetValue(prototype.Name, out var existing) && existing.ExtraArgsResolver is not null)
            {
                prototype.ExtraArgsResolver = existing.ExtraArgsResolver;
            }

            Library[prototype.Name] = prototype;
        }
    }

    private static bool TryParseSignature(string line, out FunctionPrototype prototype)
    {
        prototype = null!;

        var separatorIndex = line.IndexOf(" :: ", StringComparison.Ordinal);
        if (separatorIndex < 0)
        {
            return false;
        }

        var signature = CleanupTypeTokens(line[(separatorIndex + 4)..]);
        var openParen = signature.IndexOf('(');
        var closeParen = signature.LastIndexOf(')');
        if (openParen <= 0 || closeParen <= openParen)
        {
            return false;
        }

        var prefix = signature[..openParen].Trim();
        var argsText = signature[(openParen + 1)..closeParen].Trim();

        var lastSpace = prefix.LastIndexOf(' ');
        if (lastSpace <= 0 || lastSpace >= prefix.Length - 1)
        {
            return false;
        }

        var returnTypeText = prefix[..lastSpace].Trim();
        var functionName = prefix[(lastSpace + 1)..].Trim();
        if (!Regex.IsMatch(functionName, @"^[A-Za-z_]\w*$"))
        {
            return false;
        }

        if (!TryParseDataType(returnTypeText, out var returnType))
        {
            return false;
        }

        var arguments = new List<DataType>();
        var isVariadic = false;

        if (!string.Equals(argsText, "void", StringComparison.Ordinal))
        {
            foreach (var rawArg in SplitArguments(argsText))
            {
                var arg = rawArg.Trim();
                if (arg.Length == 0)
                {
                    continue;
                }

                if (arg == "...")
                {
                    isVariadic = true;
                    continue;
                }

                if (!TryParseArgument(arg, out var argumentType))
                {
                    return false;
                }

                arguments.Add(argumentType);
            }
        }

        prototype = new FunctionPrototype
        {
            Name = functionName,
            ReturnType = returnType,
            Arguments = arguments,
            IsVariadic = isVariadic,
            ExtraArgsResolver = GetVariadicResolver(functionName, arguments, isVariadic)
        };

        return true;
    }

    private static IEnumerable<string> SplitArguments(string argsText)
    {
        if (string.IsNullOrWhiteSpace(argsText))
        {
            yield break;
        }

        var depth = 0;
        var start = 0;

        for (var i = 0; i < argsText.Length; i++)
        {
            switch (argsText[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case ',' when depth == 0:
                    yield return argsText[start..i];
                    start = i + 1;
                    break;
            }
        }

        yield return argsText[start..];
    }

    private static bool TryParseArgument(string argText, out DataType? dataType)
    {
        dataType = null;

        if (argText.Contains("(*)", StringComparison.Ordinal) || argText.Contains('[', StringComparison.Ordinal))
        {
            return TryParseDataType("void *", out dataType);
        }

        var cleaned = CleanupTypeTokens(argText);
        if (TryParseDataType(cleaned, out dataType))
        {
            return true;
        }

        var lastSpace = cleaned.LastIndexOf(' ');
        return lastSpace > 0 && TryParseDataType(cleaned[..lastSpace], out dataType);
    }

    private static bool TryParseDataType(string typeText, out DataType dataType)
    {
        dataType = default;

        var cleaned = CleanupTypeTokens(typeText);
        if (cleaned.Length == 0)
        {
            return false;
        }

        var isPointer = cleaned.Contains('*');
        cleaned = cleaned.Replace("*", " ");
        cleaned = Regex.Replace(cleaned, @"\b(const|volatile|restrict|__restrict|__restrict__|signed|unsigned|register)\b", " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();

        if (cleaned == "void")
        {
            dataType = new DataType(Primitives.Void, isPointer);
            return true;
        }

        if (cleaned.Contains("bool", StringComparison.Ordinal))
        {
            dataType = new DataType(Primitives.Boolean, isPointer);
            return true;
        }

        if (cleaned.Contains("float", StringComparison.Ordinal))
        {
            dataType = new DataType(Primitives.Float, isPointer);
            return true;
        }

        if (cleaned.Contains("double", StringComparison.Ordinal))
        {
            dataType = new DataType(Primitives.Double, isPointer);
            return true;
        }

        if (cleaned.Contains("char", StringComparison.Ordinal) || cleaned.Contains("wchar_t", StringComparison.Ordinal))
        {
            dataType = new DataType(Primitives.Char, isPointer);
            return true;
        }

        if (cleaned.Contains("short", StringComparison.Ordinal))
        {
            dataType = new DataType(Primitives.Short, isPointer);
            return true;
        }

        if (cleaned.Contains("long", StringComparison.Ordinal) || cleaned.Contains("size_t", StringComparison.Ordinal) ||
            cleaned.Contains("ssize_t", StringComparison.Ordinal) || cleaned.Contains("time_t", StringComparison.Ordinal) ||
            cleaned.Contains("intptr_t", StringComparison.Ordinal) || cleaned.Contains("uintptr_t", StringComparison.Ordinal) ||
            cleaned.Contains("intmax_t", StringComparison.Ordinal) || cleaned.Contains("uintmax_t", StringComparison.Ordinal))
        {
            dataType = new DataType(Primitives.Long, isPointer);
            return true;
        }

        if (cleaned.Contains("int", StringComparison.Ordinal) || cleaned.Contains("_t", StringComparison.Ordinal) ||
            cleaned.StartsWith("struct ", StringComparison.Ordinal) || cleaned.StartsWith("union ", StringComparison.Ordinal) ||
            cleaned.StartsWith("enum ", StringComparison.Ordinal))
        {
            dataType = new DataType(Primitives.Integer, isPointer);
            return true;
        }

        return false;
    }

    private static string CleanupTypeTokens(string text)
    {
        var cleaned = text.Trim();
        cleaned = Regex.Replace(cleaned, @"__attribute__\s*\(\(.*?\)\)", " ");
        cleaned = Regex.Replace(cleaned, @"__fa\s*\(.*?\)", " ");
        cleaned = Regex.Replace(cleaned, @"\b(__wur|__setjmp_attr|__nothrow__)\b", " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        return cleaned;
    }

    private static Func<BlockContext, int>? GetVariadicResolver(string functionName, List<DataType> arguments, bool isVariadic)
    {
        if (!isVariadic)
        {
            return null;
        }

        var formatArgIndex = functionName switch
        {
            "printf" => 0,
            "sprintf" => 1,
            "fprintf" => 1,
            "snprintf" => 2,
            _ => -1
        };

        if (formatArgIndex < 0 || formatArgIndex >= arguments.Count || arguments[formatArgIndex] != new DataType(Primitives.Char, true))
        {
            return null;
        }

        string[] argRegs = ["rdi", "rsi", "rdx", "rcx", "r8", "r9"];
        if (formatArgIndex >= argRegs.Length)
        {
            return null;
        }

        return ctx => CountFormatSpecifiers(ctx, argRegs[formatArgIndex]);
    }

    private static int CountFormatSpecifiers(BlockContext ctx, string regName)
    {
        var val = ctx.GetRegister(regName);
        if (val.Type != SymbolicType.String || string.IsNullOrEmpty(val.Representation)) return 0;

        return Regex.Matches(val.Representation, @"(?<!%)%[^-1-9\s%.][^\s%]*").Count;
    }

    public static (string, List<string>) ResolveArguments(string funcName, BlockContext context)
    {
        string[] argRegs = ["rdi", "rsi", "rdx", "rcx", "r8", "r9"];

        if (!Library.TryGetValue(funcName, out var proto))
        {
            return (proto != null ? proto.ReturnType.GetDataString() : "", GrabNonEmptyArgs(argRegs, context));
        }

        var args = new List<string>();
        var baseCount = proto.Arguments.Count;
        var extraCount = proto.ExtraArgsResolver?.Invoke(context) ?? 0;
        var totalToTake = Math.Min(baseCount + extraCount, argRegs.Length);

        for (var i = 0; i < totalToTake; i++)
        {
            args.Add(context.GetRegister(argRegs[i]).ToString());
        }

        return (proto.ReturnType.GetDataString(), args);
    }

    private static List<string> GrabNonEmptyArgs(string[] regs, BlockContext ctx)
    {
        var args = new List<string>();
        foreach (var reg in regs)
        {
            var val = ctx.GetRegister(reg);
            if (val.Type == SymbolicType.Register) break;
            args.Add(val.ToString());
        }
        return args;
    }

    public static string? ResolveFunctionName(AsmInstruction instr, BlockContext context, DataResolver dataResolver)
    {
        return instr.Operands[0] switch
        {
            ImmediateOperand imm => imm.ReferenceName,
            LabelOperand lab => lab.ReferenceName,
            MemoryOperand mem => mem.ReferenceName,
            RegisterOperand reg => ResolveDynamicCall(reg, context, dataResolver),
            _ => null
        };
    }

    public static string ResolveDynamicCall(RegisterOperand reg, BlockContext context, DataResolver dataResolver)
    {
        var regVal = context.GetRegister(reg.Formatted);
        if (regVal.Type == SymbolicType.GlobalPointer || regVal.Type == SymbolicType.String)
            return regVal.Representation;

        return dataResolver.ResolveAddress(regVal.NumericValue).Representation;
    }
    */
}
