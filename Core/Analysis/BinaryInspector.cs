using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevZ.Core.Decompilation;
using RevZ.Core.Elf;

namespace RevZ.Core.Analysis;

/// <summary>Lossless inspection of the loaded ELF image; never reads process memory.</summary>
public sealed partial class BinaryInspector(Decompiler decompiler)
{
    public const string Source = "Static ELF image at link-time virtual addresses, not runtime process memory.";
    public const int MaximumReadLength = 4096;
    private const ulong AllocatedFlag = 2;
    private const uint NoBits = 8;
    private ElfFile File => decompiler.File;

    public BinaryBytes GetBytes(string address, int length)
    {
        ValidateReadLength(length);
        var value = ResolveAddress(address);
        var (bytes, regions) = ReadRange(value, length);
        return FormatBytes(value, value, bytes, regions);
    }

    public IReadOnlyList<BinarySectionInfo> ListSections() => File.Sections.Select(section => new BinarySectionInfo(
        section.Name, section.Header.Type == NoBits ? "NOBITS" : $"0x{section.Header.Type:X}",
        Hex(section.Header.Address), Hex(section.Header.Offset), section.Header.Size,
        section.Header.Type == NoBits ? 0 : section.Data.Length,
        IsAllocated(section), (section.Header.Flags & 1) != 0, (section.Header.Flags & 4) != 0,
        section.Header.Type == NoBits)).ToArray();

    public BinarySectionBytes GetSectionBytes(string name, ulong offset, int length)
    {
        ValidateReadLength(length);
        var section = File.GetSection(name) ?? throw new ArgumentException($"Section '{name}' was not found.");
        if (offset > section.Header.Size)
            throw new ArgumentOutOfRangeException(nameof(offset), "Offset exceeds the section size.");
        var count = (int)Math.Min((ulong)length, section.Header.Size - offset);
        var bytes = new byte[count];
        if (section.Header.Type != NoBits)
        {
            if (offset > (ulong)section.Data.Length || (ulong)count > (ulong)section.Data.Length - offset)
                throw new InvalidDataException($"Section '{name}' is truncated in the loaded ELF.");
            section.Data.AsSpan((int)offset, count).CopyTo(bytes);
        }
        ulong? address = IsAllocated(section) ? checked(section.Header.Address + offset) : null;
        var fileOffset = section.Header.Type == NoBits ? null : Hex(checked(section.Header.Offset + offset));
        var regions = new[] { new BinaryReadRegion(name, address.HasValue ? Hex(address.Value) : null,
            count, fileOffset, section.Header.Type == NoBits) };
        var next = offset + (ulong)count;
        return new BinarySectionBytes(name, offset, section.Header.Size, next < section.Header.Size,
            next < section.Header.Size ? next : null, FormatBytes(address, address ?? offset, bytes, regions));
    }

    public BinaryGlobal GetGlobal(string addressOrName, string type)
    {
        var address = ResolveAddress(addressOrName);
        var symbol = File.Symbols.FirstOrDefault(candidate => candidate.Entry.Section != 0
            && candidate.Entry.Address == address && candidate.Type == ElfSymbolType.Object);
        var normalized = type.ToLowerInvariant() switch
        {
            "pointer" => File.Is64Bit ? "u64" : "u32",
            "uint8" => "u8", "int8" => "i8", "uint16" => "u16", "int16" => "i16",
            "uint32" => "u32", "int32" => "i32", "uint64" => "u64", "int64" => "i64",
            "float" => "f32", "double" => "f64", var name => name
        };
        var width = normalized switch
        {
            "u8" or "i8" => 1, "u16" or "i16" => 2,
            "u32" or "i32" or "f32" => 4, "u64" or "i64" or "f64" => 8,
            _ => throw new ArgumentException("Type must be u8/i8/u16/i16/u32/i32/u64/i64/f32/f64/pointer.")
        };
        var (bytes, regions) = ReadRange(address, width);
        var bits = ReadUnsigned(bytes);
        var value = normalized switch
        {
            "i8" => unchecked((sbyte)bits).ToString(CultureInfo.InvariantCulture),
            "i16" => unchecked((short)bits).ToString(CultureInfo.InvariantCulture),
            "i32" => unchecked((int)bits).ToString(CultureInfo.InvariantCulture),
            "i64" => unchecked((long)bits).ToString(CultureInfo.InvariantCulture),
            "f32" => BitConverter.Int32BitsToSingle(unchecked((int)bits)).ToString("R", CultureInfo.InvariantCulture),
            "f64" => BitConverter.Int64BitsToDouble(unchecked((long)bits)).ToString("R", CultureInfo.InvariantCulture),
            _ => bits.ToString(CultureInfo.InvariantCulture)
        };
        return new BinaryGlobal(Hex(address), symbol?.Name, symbol?.Type.ToString(), symbol?.Entry.Size,
            normalized, File.IsLittleEndian ? "little" : "big", value, FormatBytes(address, address, bytes, regions));
    }

    public BinaryString GetStringAt(string address, int maxLength, string encoding)
    {
        ValidateReadLength(maxLength);
        var (decoder, unit) = GetEncoding(encoding);
        if (maxLength % unit != 0)
            throw new ArgumentException("For UTF-16, maxLength must be an even byte count.");
        var start = ResolveAddress(address);
        var bytes = new List<byte>();
        var terminated = false;
        var stop = "max_length";
        for (var index = 0; index < maxLength; index += unit)
        {
            var current = checked(start + (ulong)index);
            if (FindSection(current) is null || FindSection(checked(current + (ulong)unit - 1)) is null)
            {
                if (index == 0)
                    throw new ArgumentException($"Address {Hex(current)} is not mapped by allocated ELF sections.");
                stop = "end_of_mapping";
                break;
            }
            var (part, _) = ReadRange(current, unit);
            if (part.All(value => value == 0))
            {
                terminated = true;
                stop = "null_terminator";
                break;
            }
            bytes.AddRange(part);
        }
        var raw = bytes.ToArray();
        string? text = null;
        string? decodeError = null;
        try { text = decoder.GetString(raw); }
        catch (DecoderFallbackException) { decodeError = "Invalid encoding; use Hex or EscapedBytes for the exact bytes."; }
        return new BinaryString(Hex(start), decoder.WebName, raw.Length, Convert.ToHexString(raw), EscapeBytes(raw),
            text, terminated, stop, decodeError);
    }

    private (byte[] Bytes, IReadOnlyList<BinaryReadRegion> Regions) ReadRange(ulong address, int length)
    {
        if (length > 0 && address > ulong.MaxValue - (ulong)(length - 1))
            throw new ArgumentOutOfRangeException(nameof(address), "The read would overflow the virtual address space.");
        var bytes = new byte[length];
        var regions = new List<BinaryReadRegion>();
        for (var copied = 0; copied < length;)
        {
            var current = address + (ulong)copied;
            var section = FindSection(current)
                ?? throw new ArgumentException($"Address {Hex(current)} is not mapped by allocated ELF sections. {Source}");
            var offset = current - section.Header.Address;
            var count = (int)Math.Min((ulong)(length - copied), section.Header.Size - offset);
            if (section.Header.Type != NoBits)
            {
                if (offset > (ulong)section.Data.Length || (ulong)count > (ulong)section.Data.Length - offset)
                    throw new InvalidDataException($"Section '{section.Name}' is truncated in the loaded ELF.");
                section.Data.AsSpan((int)offset, count).CopyTo(bytes.AsSpan(copied));
            }
            regions.Add(new BinaryReadRegion(section.Name, Hex(current), count,
                section.Header.Type == NoBits ? null : Hex(checked(section.Header.Offset + offset)), section.Header.Type == NoBits));
            copied += count;
        }
        return (bytes, regions);
    }

    private ElfSection? FindSection(ulong address) => File.Sections.FirstOrDefault(section => IsAllocated(section)
        && address >= section.Header.Address && address - section.Header.Address < section.Header.Size);

    private ulong ResolveAddress(string addressOrName)
    {
        if (TryParseUnsigned(addressOrName, out var address))
            return address;
        var addresses = NamedAddresses(addressOrName).Distinct().ToArray();
        return addresses.Length switch
        {
            1 => addresses[0],
            0 => throw new ArgumentException($"'{addressOrName}' is neither a decimal/0x address nor a known defined symbol."),
            _ => throw new ArgumentException($"Symbol '{addressOrName}' has multiple addresses; pass an explicit address.")
        };
    }

    private IEnumerable<ulong> NamedAddresses(string name) => File.Symbols
        .Where(symbol => symbol.Name == name && symbol.Entry.Section != 0 && symbol.Entry.Section < File.Sections.Count)
        .Select(symbol => symbol.Entry.Address)
        .Concat(File.Functions.Where(function => function.Name == name).Select(function => function.Address));

    private static bool TryParseUnsigned(string value, out ulong number)
    {
        value = value.Trim();
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out number)
            : ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }

    private ulong ReadUnsigned(ReadOnlySpan<byte> bytes)
    {
        ulong value = 0;
        for (var index = 0; index < bytes.Length; index++)
            value |= (ulong)bytes[index] << ((File.IsLittleEndian ? index : bytes.Length - index - 1) * 8);
        return value;
    }

    private static BinaryBytes FormatBytes(ulong? address, ulong dumpStart, byte[] bytes, IReadOnlyList<BinaryReadRegion> regions)
    {
        var dump = new StringBuilder();
        for (var offset = 0; offset < bytes.Length; offset += 16)
        {
            dump.Append(Hex(checked(dumpStart + (ulong)offset))).Append(": ");
            var count = Math.Min(16, bytes.Length - offset);
            for (var index = 0; index < count; index++)
            {
                if (index > 0) dump.Append(' ');
                dump.Append(bytes[offset + index].ToString("X2", CultureInfo.InvariantCulture));
            }
            dump.AppendLine();
        }
        return new BinaryBytes(address.HasValue ? Hex(address.Value) : null, bytes.Length,
            Convert.ToHexString(bytes), dump.ToString(), regions);
    }

    private static (Encoding Decoder, int Unit) GetEncoding(string encoding) => encoding.ToLowerInvariant() switch
    {
        "utf-8" or "utf8" => (new UTF8Encoding(false, true), 1),
        "ascii" => (Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback), 1),
        "latin1" or "latin-1" => (Encoding.Latin1, 1),
        "utf-16le" => (new UnicodeEncoding(false, false, true), 2),
        "utf-16be" => (new UnicodeEncoding(true, false, true), 2),
        _ => throw new ArgumentException("Encoding must be utf-8, ascii, latin1, utf-16le, or utf-16be.")
    };

    private static string EscapeBytes(byte[] bytes)
    {
        var escaped = new StringBuilder();
        foreach (var value in bytes)
            escaped.Append(value is >= 32 and < 127 && value is not (byte)'\\' and not (byte)'"'
                ? ((char)value).ToString() : $"\\x{value:X2}");
        return escaped.ToString();
    }

    private static void ValidateReadLength(int length)
    {
        if (length < 1 || length > MaximumReadLength)
            throw new ArgumentOutOfRangeException(nameof(length), $"Length must be between 1 and {MaximumReadLength} bytes; use paged reads.");
    }

    private static bool IsAllocated(ElfSection section) => (section.Header.Flags & AllocatedFlag) != 0;
    private static string Hex(ulong value) => $"0x{value:X}";
}
