using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using RevZ.Core.Elf;

namespace RevZ.Core.Patching;

/// <summary>Replaces one file-backed instruction without changing the ELF layout.</summary>
public sealed class InstructionPatcher
{
    private readonly byte[] _image;
    private readonly X86DisassembleMode _mode;

    public ulong Address { get; }
    public int FileOffset { get; }
    public int Length { get; }
    public string OriginalBytes { get; }
    public string OriginalInstruction { get; }

    public InstructionPatcher(ElfFile file, ReadOnlyMemory<byte> image, AsmInstruction instruction)
    {
        if (!file.IsLittleEndian || file.Architecture is not (ElfArch.x86 or ElfArch.x64)
            || file.Is64Bit != (file.Architecture == ElfArch.x64))
            throw new InvalidOperationException("Instruction patching requires a little-endian x86 or x64 ELF.");

        if (file.Type is not (ElfType.Exec or ElfType.Dyn))
            throw new InvalidOperationException("Only executable and shared-object ELF files can be patched.");

        Address = instruction.Address;
        Length = instruction.Bytes.Length;

        if (Length is < 1 or > 15 || Address > ulong.MaxValue - (ulong)Length)
            throw new InvalidOperationException("The selected instruction has no valid encoded bytes.");

        _mode = file.Is64Bit ? X86DisassembleMode.Bit64 : X86DisassembleMode.Bit32;
        _image = image.ToArray();
        FileOffset = FindFileOffset(file, _image, Address, Length);

        if (!_image.AsSpan(FileOffset, Length).SequenceEqual(instruction.Bytes))
            throw new InvalidOperationException("The selected instruction does not match the loaded ELF bytes. Reload the file.");

        var section = file.Sections.FirstOrDefault(section => section.Header.Type == 1
            && (section.Header.Flags & 6) == 6 && Address >= section.Header.Address
            && Address - section.Header.Address < (ulong)section.Data.Length
            && (ulong)Length <= (ulong)section.Data.Length - (Address - section.Header.Address));

        if (section is null || !section.Data.AsSpan((int)(Address - section.Header.Address), Length)
                .SequenceEqual(instruction.Bytes))
            throw new InvalidOperationException("The instruction must belong to a file-backed executable section.");

        CheckRelocations(file);
        OriginalBytes = BitConverter.ToString(instruction.Bytes).Replace('-', ' ');
        OriginalInstruction = Decode(instruction.Bytes);
    }

    public byte[] ParseBytes(string text)
    {
        var compact = string.Concat(text.Where(character => !char.IsWhiteSpace(character)));

        if (compact.Length != Length * 2)
            throw new ArgumentException($"Enter exactly {Length} bytes ({Length * 2} hexadecimal digits).");

        try
        {
            return Convert.FromHexString(compact);
        }
        catch (FormatException)
        {
            throw new ArgumentException("Use hexadecimal byte pairs, for example 85 C0.");
        }
    }

    public string Preview(byte[] replacement) => Decode(replacement);

    public byte[] Assemble(string text)
        => IntelInstructionAssembler.Assemble(text, _mode == X86DisassembleMode.Bit64 ? 64 : 32, Address);

    public byte[] Apply(byte[] replacement)
    {
        Decode(replacement);
        var result = _image.ToArray();
        replacement.CopyTo(result, FileOffset);
        return result;
    }

    private string Decode(byte[] bytes)
    {
        if (bytes.Length != Length)
            throw new ArgumentException($"The replacement must be exactly {Length} bytes long.");

        using var decoder = CapstoneDisassembler.CreateX86Disassembler(_mode);
        decoder.DisassembleSyntax = DisassembleSyntax.Intel;
        decoder.EnableSkipDataMode = false;
        var instructions = decoder.Disassemble(bytes, unchecked((long)Address));

        if (instructions.Length != 1 || instructions[0].Bytes.Length != Length)
            throw new ArgumentException("The bytes must encode exactly one complete instruction, with no trailing bytes.");

        var instruction = instructions[0];
        return string.IsNullOrEmpty(instruction.Operand) ? instruction.Mnemonic
            : $"{instruction.Mnemonic} {instruction.Operand}";
    }

    private static int FindFileOffset(ElfFile file, ReadOnlySpan<byte> image, ulong address, int length)
    {
        var headerLength = file.Is64Bit ? 64 : 52;

        if (image.Length < headerLength || !image[..4].SequenceEqual(new byte[] { 0x7F, 69, 76, 70 })
            || image[4] != (file.Is64Bit ? 2 : 1) || image[5] != 1
            || BinaryPrimitives.ReadUInt16LittleEndian(image[16..]) != (ushort)file.Type
            || BinaryPrimitives.ReadUInt16LittleEndian(image[18..]) != (ushort)file.Architecture)
            throw new InvalidDataException("The loaded image does not match the ELF header.");

        var tableOffset = file.Is64Bit
            ? BinaryPrimitives.ReadUInt64LittleEndian(image[32..])
            : BinaryPrimitives.ReadUInt32LittleEndian(image[28..]);
        var entrySize = BinaryPrimitives.ReadUInt16LittleEndian(image[(file.Is64Bit ? 54 : 42)..]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(image[(file.Is64Bit ? 56 : 44)..]);

        if (count is 0 or ushort.MaxValue || entrySize < (file.Is64Bit ? 56 : 32)
            || tableOffset > (ulong)image.Length || (ulong)count * entrySize > (ulong)image.Length - tableOffset)
            throw new InvalidDataException("The ELF program header table is missing or unsupported.");

        int? result = null;
        for (var index = 0; index < count; index++)
        {
            var header = image.Slice(checked((int)(tableOffset + (ulong)index * entrySize)), entrySize);

            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 1)
                continue; // PT_LOAD

            var flags = BinaryPrimitives.ReadUInt32LittleEndian(header[(file.Is64Bit ? 4 : 24)..]);

            if ((flags & 1) == 0)
                continue; // PF_X

            var offset = file.Is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(header[8..])
                : BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            var baseAddress = file.Is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(header[16..])
                : BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
            var fileSize = file.Is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(header[32..])
                : BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);

            if (address < baseAddress || address - baseAddress > fileSize
                || (ulong)length > fileSize - (address - baseAddress))
                continue;

            if (offset > (ulong)image.Length || fileSize > (ulong)image.Length - offset)
                throw new InvalidDataException("The executable segment is truncated.");

            var mapped = checked((int)(offset + address - baseAddress));

            if (result.HasValue && result.Value != mapped)
                throw new InvalidDataException("The instruction has ambiguous ELF segment mappings.");

            result = mapped;
        }
        return result ?? throw new InvalidOperationException("The instruction is outside file-backed executable segments.");
    }

    private void CheckRelocations(ElfFile file)
    {
        foreach (var section in file.Sections.Where(section => section.Header.Type is 4 or 9))
        {
            var minimumSize = file.Is64Bit ? (section.Header.Type == 4 ? 24 : 16)
                : section.Header.Type == 4 ? 12 : 8;
            var entrySize = section.Header.EntrySize == 0 ? (ulong)minimumSize : section.Header.EntrySize;

            if (entrySize < (ulong)minimumSize || entrySize > int.MaxValue
                || section.Header.Size != (ulong)section.Data.Length || (ulong)section.Data.Length % entrySize != 0)
                throw new InvalidDataException("The ELF relocation table is truncated or unsupported.");

            for (var offset = 0; offset < section.Data.Length; offset += (int)entrySize)
            {
                var entry = section.Data.AsSpan(offset);
                var target = file.Is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(entry)
                    : BinaryPrimitives.ReadUInt32LittleEndian(entry);
                var info = file.Is64Bit ? BinaryPrimitives.ReadUInt64LittleEndian(entry[8..])
                    : BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
                var type = file.Is64Bit ? (uint)info : (uint)(info & 0xFF);

                if (type == 0)
                    continue;

                // Conservatively reserve a pointer-sized relocation field (two for TLSDESC).
                var width = file.Is64Bit ? type == 36 ? 16UL : 8UL : 4UL;

                if (target < Address + (ulong)Length && (target >= Address || Address - target < width))
                    throw new InvalidOperationException("This instruction overlaps an ELF relocation and cannot be patched yet.");
            }
        }
    }

    public static async Task SaveAsync(string destination, byte[] image, string sourcePath)
    {
        var path = Path.GetFullPath(destination);
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".revz-{Guid.NewGuid():N}.tmp");

        try
        {
            await File.WriteAllBytesAsync(temporary, image);

            if (!OperatingSystem.IsWindows() && File.Exists(sourcePath))
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(sourcePath));

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
