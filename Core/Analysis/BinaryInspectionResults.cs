using System.Collections.Generic;

namespace RevZ.Core.Analysis;

public sealed record BinaryReadRegion(string Section, string? Address, int Length, string? FileOffset, bool ZeroInitialized);

public sealed record BinaryBytes(string? Address, int Length, string Hex, string HexDump,
    IReadOnlyList<BinaryReadRegion> Regions, string Source = BinaryInspector.Source);

public sealed record BinarySectionInfo(string Name, string Type, string Address, string FileOffset,
    ulong Size, int FileBytes, bool Allocated, bool Writable, bool Executable, bool ZeroInitialized);

public sealed record BinarySectionBytes(string Section, ulong Offset, ulong SectionSize, bool HasMore,
    ulong? NextOffset, BinaryBytes Data);

public sealed record BinaryGlobal(string Address, string? Symbol, string? SymbolKind, ulong? SymbolSize,
    string Type, string Endianness, string NumericValue, BinaryBytes Data,
    string TypeSource = "Caller-selected primitive interpretation; ELF symbols do not encode C data types.");

public sealed record BinaryString(string Address, string Encoding, int ByteLength, string Hex, string EscapedBytes,
    string? Text, bool NullTerminated, string StopReason, string? DecodeError, string Source = BinaryInspector.Source);

public sealed record BinaryReference(string FromAddress, string? ToAddress, string? TargetName,
    string Function, string Kind, int AccessSize, string Instruction);

public sealed record BinaryImmediateMatch(string Address, string Function, int OperandIndex, int Size,
    string SignedValue, string HexValue, string Instruction);

public sealed record BinaryByteMatch(string? Address, string Section, ulong SectionOffset, string FileOffset);

public sealed record BinarySearchResults<T>(IReadOnlyList<T> Matches, int Offset, bool HasMore, int? NextOffset,
    string Coverage);
