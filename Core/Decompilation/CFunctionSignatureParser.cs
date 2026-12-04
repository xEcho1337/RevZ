using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using RevZ.Core.Elf;
using RevZ.Core.IR;

namespace RevZ.Core.Decompilation;

internal sealed class CFunctionSignatureParser(ElfArch architecture)
{
    public bool TryParse(
        string signature,
        out TypeInfo returnType,
        out ImmutableArray<(TypeInfo, string)> parameters,
        out bool variadic)
    {
        returnType = new UnknownType((byte)(architecture == ElfArch.x64 ? 8 : 4));
        parameters = [];
        variadic = false;

        var match = Regex.Match(signature, @"^(?<return>.*?)\b[A-Za-z_]\w*\s*\((?<parameters>.*)\)\s*;?$");

        if (!match.Success)
            return false;

        returnType = ParseCType(match.Groups["return"].Value);
        var parameterText = match.Groups["parameters"].Value.Trim();

        if (parameterText.Length == 0 || parameterText == "void")
            return true;

        var parsed = new List<(TypeInfo, string)>();
        foreach (var rawParameter in parameterText.Split(','))
        {
            var parameter = rawParameter.Trim();

            if (parameter == "...")
            {
                variadic = true;
                continue;
            }

            parsed.Add((ParseCType(parameter), $"param{parsed.Count}"));
        }

        parameters = parsed.ToImmutableArray();
        return true;
    }

    private TypeInfo ParseCType(string text)
    {
        var normalized = Regex.Replace(text, @"\b(const|volatile|restrict|__restrict)\b", "")
            .Replace(" ", string.Empty)
            .Trim();
        var pointer = normalized.Contains('*');
        var baseName = normalized.Replace("*", string.Empty, StringComparison.Ordinal);
        var pointerSize = (byte)(architecture == ElfArch.x64 ? 8 : 4);

        TypeInfo type = baseName switch
        {
            "void" => new VoidType(),
            "char" or "signedchar" => new IntType(true, TypeInfo.Bit8),
            "unsignedchar" => new IntType(false, TypeInfo.Bit8),
            "short" or "signedshort" => new IntType(true, TypeInfo.Bit16),
            "unsignedshort" => new IntType(false, TypeInfo.Bit16),
            "int" or "signed" or "signedint" => new IntType(true, TypeInfo.Bit32),
            "unsigned" or "unsignedint" => new IntType(false, TypeInfo.Bit32),
            "long" or "signedlong" or "longlong" or "signedlonglong"
                => new IntType(true, pointerSize),
            "unsignedlong" or "unsignedlonglong" or "size_t" or "ssize_t" or "ptrdiff_t"
                => new IntType(false, pointerSize),
            _ => new UnknownType(pointerSize),
        };

        return pointer
            ? new PointerType(type is VoidType ? new UnknownType(1) : type, pointerSize)
            : type;
    }
}
