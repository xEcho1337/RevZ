using System.Collections.Generic;

namespace RevZ.Core.Analysis;

public enum StackRegionKind
{
    Unclassified,
    Local,
    Buffer,
    Canary,
    SavedRegister,
    ReturnAddress,
    Argument
}

/// <summary>A static range relative to the stack pointer on entry, before the prologue.</summary>
public sealed record StackFrameRegion(
    long Offset,
    long Size,
    StackRegionKind Kind,
    string Name,
    bool Estimated,
    long AccessedBytes,
    ulong? MaximumWriteBytes = null);

public sealed record StackFrameLayout(
    string FunctionName,
    ulong FunctionAddress,
    int PointerSize,
    long? AllocatedBytes,
    long? StackPointerOffset,
    long? FramePointerOffset,
    bool HasReturnAddress,
    IReadOnlyList<StackFrameRegion> Regions,
    IReadOnlyList<string> Notes);
