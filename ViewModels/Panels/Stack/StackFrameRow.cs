using System;
using RevZ.Core.Analysis;

namespace RevZ.ViewModels.Panels.Stack;

public sealed class StackFrameRow(StackFrameRegion region, StackFrameLayout layout)
{
    public string Name => region.Name;
    public string Address => Offset(layout.FramePointerOffset is { } bp ? region.Offset - bp : region.Offset,
        layout.FramePointerOffset is not null ? FrameRegister : EntryRegister);
    public string Size => region.Estimated ? region.Size > 0 ? $"≈ {region.Size:N0} bytes" : "Unknown size" : $"{region.Size:N0} bytes";
    public double Height => Math.Clamp(38 + Math.Log2(Math.Max(1, region.Size)) * 3, 44, 76);
    public bool IsBuffer => region.Kind == StackRegionKind.Buffer;
    public bool IsCanary => region.Kind == StackRegionKind.Canary;
    public bool IsSaved => region.Kind == StackRegionKind.SavedRegister;
    public bool IsReturn => region.Kind == StackRegionKind.ReturnAddress;
    public bool IsUnknown => region.Kind == StackRegionKind.Unclassified;
    public bool IsArgument => region.Kind == StackRegionKind.Argument;
    private string StackRegister => layout.PointerSize == 8 ? "RSP" : "ESP";
    private string FrameRegister => layout.PointerSize == 8 ? "RBP" : "EBP";
    private string EntryRegister => $"entry {StackRegister}";

    private static string Offset(long offset, string register)
    {
        var magnitude = offset < 0 ? unchecked(0UL - (ulong)offset) : (ulong)offset;
        return offset == 0 ? register : $"{register} {(offset < 0 ? "−" : "+")} 0x{magnitude:X}";
    }
}
