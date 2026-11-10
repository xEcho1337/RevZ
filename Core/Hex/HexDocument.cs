using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RevZ.Core.Elf;

namespace RevZ.Core.Hex;

public sealed record HexSection(string Name, int Offset, int Length, ulong Address);
public sealed record HexValue(string Label, string Value);

public sealed class HexDocument(string name, byte[] data, IReadOnlyList<HexSection> sections, bool isLittleEndian)
{
    public string Name { get; } = name;
    public ReadOnlyMemory<byte> Data { get; } = data;
    public IReadOnlyList<HexSection> Sections { get; } = sections;
    public bool IsLittleEndian { get; } = isLittleEndian;
    public int Length => Data.Length;

    public static async Task<HexDocument> LoadAsync(ElfFile file)
    {
        var bytes = await System.IO.File.ReadAllBytesAsync(file.Path);
        var sections = file.Sections
            .Where(s => s.Header.Type != 8 && s.Header.Size > 0 && s.Header.Offset < (ulong)bytes.Length)
            .Select(s => new HexSection(s.Name, (int)s.Header.Offset,
                (int)Math.Min(s.Header.Size, (ulong)bytes.Length - s.Header.Offset), s.Header.Address))
            .OrderBy(s => s.Offset)
            .ToArray();
        return new HexDocument(Path.GetFileName(file.Path), bytes, sections, file.IsLittleEndian);
    }

    public HexSection? SectionAt(int offset)
        => Sections.FirstOrDefault(s => offset >= s.Offset && offset - s.Offset < s.Length);

    public bool TryGetOffset(ulong address, out int offset)
    {
        foreach (var section in Sections)
        {
            if (address < section.Address || address - section.Address >= (ulong)section.Length)
                continue;
            offset = section.Offset + (int)(address - section.Address);
            return true;
        }
        offset = 0;
        return false;
    }

    public double EntropyAt(int offset)
    {
        if (Length == 0)
            return 0;
        var start = Math.Clamp(offset, 0, Length - 1) / 256 * 256;
        var bytes = Data.Span.Slice(start, Math.Min(256, Length - start));
        Span<int> counts = stackalloc int[256];
        counts.Clear();
        foreach (var value in bytes)
            counts[value]++;
        var entropy = 0.0;
        foreach (var count in counts)
        {
            if (count == 0)
                continue;
            var probability = (double)count / bytes.Length;
            entropy -= probability * Math.Log2(probability);
        }
        return entropy;
    }

    public IReadOnlyList<HexValue> Inspect(int offset, bool littleEndian)
    {
        if (offset < 0 || offset >= Length)
            return [];
        var bytes = Data.Span[offset..];
        var values = new List<HexValue>
        {
            new("u8 / i8", $"{bytes[0]} / {unchecked((sbyte)bytes[0])}")
        };
        ulong Read(int size) => size switch
        {
            2 => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(Data.Span[offset..]) : BinaryPrimitives.ReadUInt16BigEndian(Data.Span[offset..]),
            4 => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(Data.Span[offset..]) : BinaryPrimitives.ReadUInt32BigEndian(Data.Span[offset..]),
            _ => littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(Data.Span[offset..]) : BinaryPrimitives.ReadUInt64BigEndian(Data.Span[offset..])
        };
        values.Add(new("u16 / i16", bytes.Length < 2 ? "—" : $"{Read(2)} / {unchecked((short)Read(2))}"));
        values.Add(new("u32 / i32", bytes.Length < 4 ? "—" : $"{Read(4)} / {unchecked((int)Read(4))}"));
        values.Add(new("u64 / i64", bytes.Length < 8 ? "—" : $"{Read(8)} / {unchecked((long)Read(8))}"));
        values.Add(new("f32", bytes.Length < 4 ? "—" : BitConverter.Int32BitsToSingle(unchecked((int)Read(4))).ToString("G9", CultureInfo.InvariantCulture)));
        values.Add(new("f64", bytes.Length < 8 ? "—" : BitConverter.Int64BitsToDouble(unchecked((long)Read(8))).ToString("G17", CultureInfo.InvariantCulture)));
        return values;
    }

    public string FormatHex(int offset, int length)
    {
        var bytes = Data.Slice(offset, length);
        if (length == 0)
            return string.Empty;
        return string.Create(checked(length * 3 - 1), bytes, (text, memory) =>
        {
            const string digits = "0123456789ABCDEF";
            for (var i = 0; i < memory.Length; i++)
            {
                var value = memory.Span[i];
                text[i * 3] = digits[value >> 4];
                text[i * 3 + 1] = digits[value & 15];
                if (i < memory.Length - 1)
                    text[i * 3 + 2] = ' ';
            }
        });
    }

    public int Find(HexPattern pattern, int start, bool backwards, CancellationToken cancellationToken)
    {
        var last = Length - pattern.Bytes.Length;
        if (last < 0 || pattern.Bytes.Length == 0)
            return -1;
        cancellationToken.ThrowIfCancellationRequested();
        start = backwards ? Math.Clamp(start, -1, last) : Math.Clamp(start, 0, last + 1);
        if (pattern.Bytes.All(b => b.HasValue))
        {
            var exact = pattern.Bytes.Select(b => b!.Value).ToArray();
            if (backwards)
            {
                var found = start < 0 ? -1 : Data.Span[..(start + exact.Length)].LastIndexOf(exact);
                cancellationToken.ThrowIfCancellationRequested();
                return found >= 0 ? found : Data.Span.LastIndexOf(exact);
            }
            else
            {
                var found = Data.Span[start..].IndexOf(exact);
                cancellationToken.ThrowIfCancellationRequested();
                return found >= 0 ? start + found : Data.Span.IndexOf(exact);
            }
        }
        int Scan(int from, int to, int step)
        {
            for (var i = from; step > 0 ? i <= to : i >= to; i += step)
            {
                if ((i & 4095) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                var matches = true;
                for (var j = 0; j < pattern.Bytes.Length; j++)
                {
                    if (pattern.Bytes[j] is not { } value || Data.Span[i + j] == value)
                        continue;
                    matches = false;
                    break;
                }
                if (matches)
                    return i;
            }
            return -1;
        }
        var wildcardMatch = backwards ? Scan(start, 0, -1) : Scan(start, last, 1);
        return wildcardMatch >= 0 ? wildcardMatch : backwards ? Scan(last, start + 1, -1) : Scan(0, start - 1, 1);
    }
}

public sealed record HexPattern(byte?[] Bytes)
{
    public static HexPattern FromText(string text)
        => new(Encoding.UTF8.GetBytes(text).Select(b => (byte?)b).ToArray());

    public static bool TryParse(string text, out HexPattern pattern)
    {
        var compact = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c is not ':' and not '-'));
        pattern = new HexPattern([]);
        if (compact.Length == 0 || compact.Length % 2 != 0)
            return false;
        var bytes = new byte?[compact.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            var pair = compact.AsSpan(i * 2, 2);
            if (pair.SequenceEqual("??"))
                continue;
            if (!byte.TryParse(pair, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
                return false;
            bytes[i] = value;
        }
        pattern = new HexPattern(bytes);
        return true;
    }
}
