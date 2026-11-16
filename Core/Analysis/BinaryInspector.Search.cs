using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using RevZ.Core.Elf;
using RevZ.Core.Hex;
using RevZ.Core.Utils;

namespace RevZ.Core.Analysis;

public sealed partial class BinaryInspector
{
    private const string ReferenceCoverage = "Decoded static instruction operands only; indirect runtime targets and data-stored pointers are not resolved. Address-immediate candidates are not proven references. Memory branches refer to pointer slots, not resolved callees.";

    public BinarySearchResults<BinaryReference> GetXrefsTo(string addressOrName, int length, int limit, int offset,
        CancellationToken cancellationToken = default)
    {
        ValidateReadLength(length);
        var addresses = TryParseUnsigned(addressOrName, out var address)
            ? new[] { address }
            : NamedAddresses(addressOrName).Concat(File.Relocations.Where(pair => pair.Value == addressOrName)
                .Select(pair => pair.Key)).Distinct().ToArray();
        if (addresses.Length == 0)
            throw new ArgumentException($"No symbol, function, or relocation named '{addressOrName}' was found.");
        if (addresses.Any(start => start > ulong.MaxValue - (ulong)(length - 1)))
            throw new ArgumentOutOfRangeException(nameof(length), "Reference range overflows the address space.");
        return Page(References(null, cancellationToken).Where(reference => reference.ToAddress is not null
            && addresses.Any(start => TryParseUnsigned(reference.ToAddress, out var target)
                && target >= start && target - start < (ulong)length)), limit, offset, ReferenceCoverage);
    }

    public BinarySearchResults<BinaryReference> GetXrefsFrom(string function, int limit, int offset,
        CancellationToken cancellationToken = default)
        => Page(References(function, cancellationToken), limit, offset, ReferenceCoverage);

    public BinarySearchResults<BinaryByteMatch> SearchBytes(string pattern, string? sectionName, int limit, int offset,
        CancellationToken cancellationToken = default)
    {
        if (!HexPattern.TryParse(pattern, out var parsed) || parsed.Bytes.Length == 0 || parsed.Bytes.Length > MaximumReadLength)
            throw new ArgumentException($"Pattern must contain 1..{MaximumReadLength} hex bytes, with optional ?? wildcards.");
        var sections = sectionName is null
            ? File.Sections.Where(section => IsAllocated(section) && section.Header.Type != NoBits)
            : new[] { File.GetSection(sectionName) ?? throw new ArgumentException($"Section '{sectionName}' was not found.") };
        return Page(FindMatches(), limit, offset,
            "File-backed section bytes only; no runtime modifications, NOBITS, cross-section matches, or ELF headers. Overlapping matches included.");

        IEnumerable<BinaryByteMatch> FindMatches()
        {
            var exact = parsed.Bytes.All(value => value.HasValue)
                ? parsed.Bytes.Select(value => value!.Value).ToArray() : null;
            foreach (var section in sections)
            {
                if (section.Header.Type == NoBits)
                    throw new ArgumentException("NOBITS sections have no file bytes; use get_bytes for their initial zero-filled image.");
                if ((ulong)section.Data.Length < section.Header.Size)
                    throw new System.IO.InvalidDataException($"Section '{section.Name}' is truncated in the loaded ELF.");
                var count = (int)Math.Min((ulong)section.Data.Length, section.Header.Size);
                for (var index = 0; index <= count - parsed.Bytes.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (exact is not null)
                    {
                        // Bound each scan so cancellation remains responsive even in large sections.
                        var candidateCount = Math.Min(65536, count - parsed.Bytes.Length - index + 1);
                        var found = section.Data.AsSpan(index, candidateCount + exact.Length - 1).IndexOf(exact);
                        if (found < 0)
                        {
                            index += candidateCount - 1;
                            continue;
                        }
                        index += found;
                    }
                    else
                    {
                        var matches = true;
                        for (var part = 0; part < parsed.Bytes.Length; part++)
                            if (parsed.Bytes[part] is byte expected && section.Data[index + part] != expected)
                            {
                                matches = false;
                                break;
                            }
                        if (!matches) continue;
                    }
                    yield return new BinaryByteMatch(IsAllocated(section) ? Hex(checked(section.Header.Address + (ulong)index)) : null,
                        section.Name, (ulong)index, Hex(checked(section.Header.Offset + (ulong)index)));
                }
            }
        }
    }

    public BinarySearchResults<BinaryImmediateMatch> SearchImmediate(string value, string? function, int limit, int offset,
        CancellationToken cancellationToken = default)
    {
        var negative = value.TrimStart().StartsWith('-');
        long signed = 0;
        ulong unsigned = 0;
        if (negative ? !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out signed)
            : !TryParseUnsigned(value, out unsigned))
            throw new ArgumentException("Value must be signed decimal or an unsigned decimal/0x integer of at most 64 bits.");
        return Page(Matches(), limit, offset, "Immediate operands in decoded instructions only; excludes constants stored in data and memory displacements.");

        IEnumerable<BinaryImmediateMatch> Matches()
        {
            foreach (var (owner, instruction) in Instructions(function, cancellationToken))
                for (var index = 0; index < instruction.Operands.Length; index++)
                    if (instruction.Operands[index] is ImmediateOperand immediate)
                    {
                        var width = immediate.Size is > 0 and <= 8 ? immediate.Size * 8 : 64;
                        var mask = width == 64 ? ulong.MaxValue : (1UL << width) - 1;
                        var bits = unchecked((ulong)immediate.Value) & mask;
                        var signExtended = width == 64 ? unchecked((long)bits) : (long)(bits << (64 - width)) >> (64 - width);
                        if (negative ? signExtended != signed : unsigned > mask || bits != unsigned)
                            continue;
                        yield return new BinaryImmediateMatch(Hex(instruction.Address), owner.Name, index, immediate.Size,
                            signExtended.ToString(CultureInfo.InvariantCulture), Hex(bits), FormatInstruction(instruction));
                    }
        }
    }

    private IEnumerable<(ElfFunction Owner, AsmInstruction Instruction)> Instructions(string? function, CancellationToken token)
    {
        if (decompiler.Asm.Count == 0)
            throw new InvalidOperationException("Decoded assembly is not available; load and analyze a binary first.");
        var functions = decompiler.Asm.Keys.OrderBy(owner => owner.Address).ToArray();
        if (function is not null)
        {
            var matches = functions.Where(owner => owner.Name == function).ToArray();
            if (matches.Length == 0 && TryParseUnsigned(function, out var address))
                matches = functions.Where(owner => address == owner.Address
                    || (address > owner.Address && address - owner.Address < owner.Size))
                    .OrderByDescending(owner => owner.Address).Take(1).ToArray();
            if (matches.Length != 1)
                throw new ArgumentException($"Function '{function}' was not found or is ambiguous; pass its start address.");
            functions = matches;
        }
        var seen = new HashSet<ulong>();
        foreach (var owner in functions)
            foreach (var instruction in decompiler.Asm[owner].OrderBy(item => item.Address))
            {
                token.ThrowIfCancellationRequested();
                if (seen.Add(instruction.Address)) yield return (owner, instruction);
            }
    }

    private IEnumerable<BinaryReference> References(string? function, CancellationToken token)
    {
        foreach (var (owner, instruction) in Instructions(function, token))
        {
            var call = instruction.Mnemonic is "call" or "lcall";
            var branch = call || instruction.Mnemonic.StartsWith('j') || instruction.Mnemonic.StartsWith("loop", StringComparison.Ordinal);
            foreach (var operand in instruction.Operands)
            {
                ulong? target = null;
                string? targetName = null;
                var kind = "";
                var size = 0;
                switch (operand)
                {
                    case LabelOperand label:
                        target = label.Address;
                        targetName = label.ReferenceName;
                        size = label.IsMemory && instruction.Mnemonic != "lea" ? label.Size : 0;
                        kind = label.IsMemory ? branch ? call ? "indirect-call-slot" : "indirect-branch-slot"
                            : instruction.Mnemonic == "lea" ? "address-reference" : "memory-reference"
                            : branch ? call ? "direct-call" : "direct-branch" : "address-reference";
                        break;
                    case MemoryOperand { Base: null, Index: null, Segment: null } memory:
                        target = File.Is64Bit ? unchecked((ulong)memory.Displacement) : unchecked((uint)memory.Displacement);
                        targetName = memory.ReferenceName;
                        size = instruction.Mnemonic == "lea" ? 0 : memory.Size;
                        kind = branch ? call ? "indirect-call-slot" : "indirect-branch-slot"
                            : instruction.Mnemonic == "lea" ? "address-reference" : "memory-reference";
                        break;
                    case ImmediateOperand immediate:
                        var immediateAddress = File.Is64Bit ? unchecked((ulong)immediate.Value) : unchecked((uint)immediate.Value);
                        if (!branch && FindSection(immediateAddress) is null) continue;
                        target = immediateAddress;
                        targetName = immediate.ReferenceName;
                        kind = branch ? call ? "direct-call" : "direct-branch" : "address-immediate-candidate";
                        break;
                    default:
                        if (!branch) continue;
                        kind = "indirect-unresolved";
                        break;
                }
                if (target.HasValue && string.IsNullOrWhiteSpace(targetName))
                    targetName = File.Relocations.GetValueOrDefault(target.Value)
                        ?? File.Functions.FirstOrDefault(item => item.Address == target.Value)?.Name
                        ?? File.Symbols.FirstOrDefault(item => item.Entry.Section != 0 && item.Entry.Address == target.Value)?.Name;
                yield return new BinaryReference(Hex(instruction.Address), target.HasValue ? Hex(target.Value) : null,
                    targetName, owner.Name, kind, size, FormatInstruction(instruction));
            }
        }
    }

    private static string FormatInstruction(AsmInstruction instruction)
        => instruction.Mnemonic + (instruction.Operands.Length == 0 ? "" : " " + string.Join(", ", instruction.Operands.Select(OperandFormatter.Format)));

    private static BinarySearchResults<T> Page<T>(IEnumerable<T> results, int limit, int offset, string coverage)
    {
        if (limit is < 1 or > 500 || offset < 0 || offset > int.MaxValue - limit)
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be 1..500 and offset a nonnegative result index with room for a page.");
        var matches = results.Skip(offset).Take(limit + 1).ToList();
        var hasMore = matches.Count > limit;
        if (hasMore) matches.RemoveAt(limit);
        return new BinarySearchResults<T>(matches, offset, hasMore, hasMore ? offset + limit : null, coverage);
    }
}
