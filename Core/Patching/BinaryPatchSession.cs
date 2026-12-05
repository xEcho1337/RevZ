using System;
using System.Collections.Generic;
using System.Linq;
using RevZ.Core.Decompilation;
using RevZ.Core.Hex;

namespace RevZ.Core.Patching;

public sealed record InstructionPatchChange(ulong Address, int FileOffset, ReadOnlyMemory<byte> Before, ReadOnlyMemory<byte> After);

public sealed class PreparedBinaryPatch
{
    internal BinaryPatchSession Owner { get; }
    internal int Version { get; }
    internal byte[] Image { get; }
    internal InstructionPatchChange Change { get; }
    internal IReadOnlyList<RecompiledFunction> Functions { get; }

    internal PreparedBinaryPatch(BinaryPatchSession owner, int version, byte[] image,
        InstructionPatchChange change, IReadOnlyList<RecompiledFunction> functions)
    {
        Owner = owner;
        Version = version;
        Image = image;
        Change = change;
        Functions = functions;
    }
}

/// <summary>Owns the working ELF image; applying a patch performs no disk writes.</summary>
public sealed class BinaryPatchSession(Decompiler decompiler, HexDocument document)
{
    private readonly List<InstructionPatchChange> _history = [];
    private readonly object _gate = new();
    private ReadOnlyMemory<byte> _exportedImage = document.Data;
    private int _version;

    public HexDocument Document { get; private set; } = document;
    public IReadOnlyList<InstructionPatchChange> History => _history.AsReadOnly();
    public int PendingPatchCount { get; private set; }
    public bool HasUnexportedChanges => PendingPatchCount != 0;

    public PreparedBinaryPatch Prepare(ulong address, byte[] replacement)
    {
        lock (_gate)
            return PrepareCore(address, replacement);
    }

    private PreparedBinaryPatch PrepareCore(ulong address, byte[] replacement)
    {
        var original = decompiler.Asm.Values.SelectMany(items => items).FirstOrDefault(item => item.Address == address)
            ?? throw new InvalidOperationException("The selected instruction is no longer loaded.");
        var patcher = new InstructionPatcher(decompiler.File, Document.Data, original);
        var image = patcher.Apply(replacement);
        var functions = decompiler.PrepareInstructionPatch(patcher.FileOffset, replacement);
        return new PreparedBinaryPatch(this, _version, image,
            new InstructionPatchChange(address, patcher.FileOffset, original.Bytes.ToArray(), replacement.ToArray()), functions);
    }

    public IReadOnlyList<string> Commit(PreparedBinaryPatch patch)
    {
        lock (_gate)
            return CommitCore(patch);
    }

    private IReadOnlyList<string> CommitCore(PreparedBinaryPatch patch)
    {
        if (!ReferenceEquals(patch.Owner, this) || patch.Version != _version)
            throw new InvalidOperationException("The binary changed while the patch was being prepared. Try again.");

        decompiler.CommitInstructionPatch(patch.Change.FileOffset, patch.Change.After.ToArray(), patch.Functions);
        Document = new HexDocument(Document.Name, patch.Image, Document.Sections, Document.IsLittleEndian);
        _history.Add(patch.Change);
        _version++;
        UpdatePendingCount();
        return patch.Functions.Select(item => item.Function.Name).ToArray();
    }

    public IReadOnlyList<string> Apply(ulong address, byte[] replacement)
    {
        lock (_gate)
            return CommitCore(PrepareCore(address, replacement));
    }

    public void MarkExported(ReadOnlyMemory<byte> snapshot)
    {
        lock (_gate)
            MarkExportedCore(snapshot);
    }

    private void MarkExportedCore(ReadOnlyMemory<byte> snapshot)
    {
        if (snapshot.Length != Document.Length)
            throw new ArgumentException("The exported snapshot has the wrong size.");

        _exportedImage = snapshot.ToArray();
        UpdatePendingCount();
    }

    private void UpdatePendingCount()
        => PendingPatchCount = _history.DistinctBy(change => change.FileOffset).Count(change =>
            !Document.Data.Span.Slice(change.FileOffset, change.After.Length)
                .SequenceEqual(_exportedImage.Span.Slice(change.FileOffset, change.After.Length)));
}
