using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;
using Iced.Intel;

namespace RevZ.Core.Patching;

/// <summary>Parses one Intel-syntax instruction; Iced selects and encodes its machine instruction.</summary>
public static class IntelInstructionAssembler
{
    private static readonly Dictionary<string, object> Registers = typeof(AssemblerRegisters)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType.Name.StartsWith("AssemblerRegister", StringComparison.Ordinal))
        .ToDictionary(field => field.Name, field => field.GetValue(null)!, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Mnemonics = Enum.GetNames<Mnemonic>()
        .Select(name => name.ToLowerInvariant()).ToHashSet();

    private static readonly ILookup<string, MethodInfo> Methods = typeof(Assembler)
        .GetMethods(BindingFlags.Public | BindingFlags.Instance)
        .Where(method => Mnemonics.Contains(method.Name) && method.Name is not ("db" or "dw" or "dd" or "dq")
            && method.ReturnType == typeof(void))
        .ToLookup(method => method.Name);

    private static readonly HashSet<string> Prefixes = ["lock", "rep", "repe", "repz", "repne", "repnz", "xacquire", "xrelease", "bnd", "notrack"];

    public static byte[] Assemble(string text, int bitness, ulong address)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 512 || text.IndexOfAny(['\r', '\n', ';']) >= 0)
            throw new ArgumentException("Enter one assembly instruction.");

        text = text.Trim().ToLowerInvariant();
        var prefixes = new List<string>();
        string mnemonic;
        while (true)
        {
            var end = text.IndexOfAny([' ', '\t']);
            mnemonic = end < 0 ? text : text[..end];
            text = end < 0 ? string.Empty : text[end..].Trim();

            if (!Prefixes.Contains(mnemonic))
                break;

            prefixes.Add(mnemonic);
        }

        if (mnemonic == "movabs")
            mnemonic = "mov";

        if (mnemonic == "sal")
            mnemonic = "shl";

        if (!Methods.Contains(mnemonic))
            throw new ArgumentException("Unknown instruction.");

        bool? shortBranch = null;

        if (text.StartsWith("short ", StringComparison.Ordinal) || text.StartsWith("near ", StringComparison.Ordinal))
        {
            shortBranch = text.StartsWith("short ", StringComparison.Ordinal);
            text = text[(shortBranch.Value ? 6 : 5)..].Trim();
        }

        var arguments = SplitOperands(text).Select(ParseOperand).ToArray();
        foreach (var method in Methods[mnemonic].Where(method => method.GetParameters().Length == arguments.Length))
        {
            var parameters = method.GetParameters();
            var values = new object[arguments.Length];

            if (!arguments.Select((argument, index) => ConvertOperand(argument, parameters[index].ParameterType, out values[index])).All(match => match))
                continue;

            foreach (var preferShort in shortBranch.HasValue ? new[] { shortBranch.Value } : new[] { true, false })
            {
                try
                {
                    var assembler = new Assembler(bitness) { PreferShortBranch = preferShort };
                    foreach (var prefix in prefixes)
                        _ = (typeof(Assembler).GetProperty(prefix)
                            ?? throw new ArgumentException("Unsupported instruction prefix.")).GetValue(assembler);
                    method.Invoke(assembler, values);

                    if (assembler.Instructions.Count != 1)
                        continue;

                    var instruction = assembler.Instructions[0];
                    var rip = arguments.OfType<RipOperand>().SingleOrDefault();

                    if (rip is not null)
                    {
                        instruction.MemoryDisplacement64 = address;
                        var length = Encode(instruction, bitness, address).Length;
                        instruction.MemoryDisplacement64 = unchecked(address + (ulong)length + (ulong)rip.Displacement);
                    }

                    return Encode(instruction, bitness, address);
                }
                catch (TargetInvocationException exception) when (exception.InnerException is ArgumentException or InvalidOperationException)
                {
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or EncoderException)
                {
                }
            }
        }
        throw new ArgumentException($"Invalid operands for {mnemonic} in {bitness}-bit mode.");
    }

    private static byte[] Encode(Instruction instruction, int bitness, ulong address)
    {
        var writer = new ByteWriter();
        Encoder.Create(bitness, writer).Encode(instruction, address);
        return writer.Bytes.ToArray();
    }

    private static IEnumerable<string> SplitOperands(string text)
    {
        if (text.Length == 0)
            return [];

        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '[' && ++depth != 1 || text[index] == ']' && --depth != 0)
                throw new ArgumentException("Invalid memory operand.");

            if (text[index] != ',' || depth != 0)
                continue;

            result.Add(text[start..index].Trim());
            start = index + 1;
        }
        result.Add(text[start..].Trim());

        if (depth != 0 || result.Count > 5 || result.Any(string.IsNullOrEmpty))
            throw new ArgumentException("Invalid operands.");

        return result;
    }

    private static object ParseOperand(string text)
    {
        if (Registers.TryGetValue(text, out var register))
            return register;

        if (text.Contains('['))
            return ParseMemory(text);

        return ParseNumber(text);
    }

    private static BigInteger ParseNumber(string text)
    {
        var negative = text.StartsWith('-');
        var unsigned = text.StartsWith('+') || negative ? text[1..] : text;

        if (unsigned.Length > 2 && unsigned.StartsWith("0x", StringComparison.Ordinal)
            && BigInteger.TryParse("0" + unsigned[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
            return negative ? -hex : hex;

        if (BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            return value;

        throw new ArgumentException($"Invalid operand: {text}");
    }

    private static bool ConvertOperand(object operand, Type type, out object value)
    {
        if (operand is RipOperand rip)
            operand = rip.Memory;

        value = operand;

        if (type.IsInstanceOfType(operand))
            return true;

        if (operand is not BigInteger number)
            return false;

        try
        {
            value = Type.GetTypeCode(type) switch
            {
                TypeCode.SByte => (object)checked((sbyte)number),
                TypeCode.Byte => checked((byte)number),
                TypeCode.Int16 => checked((short)number),
                TypeCode.UInt16 => checked((ushort)number),
                TypeCode.Int32 => checked((int)number),
                TypeCode.UInt32 => checked((uint)number),
                TypeCode.Int64 => checked((long)number),
                TypeCode.UInt64 => checked((ulong)number),
                _ => operand
            };
            return type.IsInstanceOfType(value);
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static object ParseMemory(string text)
    {
        var match = Regex.Match(text, @"^(?:(byte|word|dword|qword|xmmword|oword|ymmword|zmmword)\s+(?:ptr\s+)?)?(?:(cs|ds|es|ss|fs|gs):)?\[(.+)\]$");

        if (!match.Success)
            throw new ArgumentException("Invalid memory operand.");

        var factory = match.Groups[1].Value switch
        {
            "byte" => AssemblerRegisters.__byte_ptr,
            "word" => AssemblerRegisters.__word_ptr,
            "dword" => AssemblerRegisters.__dword_ptr,
            "qword" => AssemblerRegisters.__qword_ptr,
            "xmmword" or "oword" => AssemblerRegisters.__xmmword_ptr,
            "ymmword" => AssemblerRegisters.__ymmword_ptr,
            "zmmword" => AssemblerRegisters.__zmmword_ptr,
            _ => AssemblerRegisters.__
        };
        factory = match.Groups[2].Value switch
        {
            "cs" => factory.cs,
            "ds" => factory.ds,
            "es" => factory.es,
            "ss" => factory.ss,
            "fs" => factory.fs,
            "gs" => factory.gs,
            _ => factory
        };
        var expression = string.Concat(match.Groups[3].Value.Where(character => !char.IsWhiteSpace(character)));
        var terms = Regex.Matches(expression, @"[+-]?[^+-]+").Select(term => term.Value).ToArray();

        if (string.Concat(terms) != expression)
            throw new ArgumentException("Invalid memory operand.");

        object? baseRegister = null;
        object? indexRegister = null;
        var scale = 1;
        var displacement = BigInteger.Zero;
        var isRip = false;
        foreach (var term in terms)
        {
            var positive = term.TrimStart('+');

            if (positive == "rip")
            {
                if (isRip)
                    throw new ArgumentException("Invalid RIP-relative operand.");

                isRip = true;
                continue;
            }

            var scaled = positive.Split('*');

            if (scaled.Length == 2 && Registers.TryGetValue(scaled[0], out var index)
                && int.TryParse(scaled[1], out var multiplier) && multiplier is 1 or 2 or 4 or 8 && indexRegister is null)
            {
                indexRegister = index;
                scale = multiplier;
            }
            else if (Registers.TryGetValue(positive, out var reg))
            {
                if (baseRegister is null)
                    baseRegister = reg;
                else if (indexRegister is null)
                    indexRegister = reg;
                else
                    throw new ArgumentException("A memory operand can have at most two registers.");
            }
            else
                displacement += ParseNumber(term);
        }

        if (displacement < long.MinValue || displacement > ulong.MaxValue)
            throw new ArgumentException("Memory displacement is out of range.");

        var offset = unchecked((long)(ulong)(displacement < 0 ? displacement + (BigInteger.One << 64) : displacement));

        if (isRip)
        {
            if (baseRegister is not null || indexRegister is not null)
                throw new ArgumentException("RIP-relative operands cannot contain another register.");

            return new RipOperand(factory[default(Label)], offset);
        }

        var memory = indexRegister switch
        {
            AssemblerRegister32 r => r * scale,
            AssemblerRegister64 r => r * scale,
            null => AssemblerRegisters.__[0L],
            _ => throw new ArgumentException("Invalid index register.")
        };
        memory = baseRegister switch
        {
            AssemblerRegister32 r => r + memory,
            AssemblerRegister64 r => r + memory,
            null => memory,
            _ => throw new ArgumentException("Invalid base register.")
        };
        return factory[memory + offset];
    }

    private sealed record RipOperand(AssemblerMemoryOperand Memory, long Displacement);

    private sealed class ByteWriter : CodeWriter
    {
        public List<byte> Bytes { get; } = [];

        public override void WriteByte(byte value) => Bytes.Add(value);
    }
}
