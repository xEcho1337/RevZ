using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using RevZ.Core.Analysis;

namespace RevZ.ViewModels.Panels.Stack;

public partial class StackViewModel : ObservableObject
{
    private const string EmptyMessage = "Select a function to inspect its stack frame.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FunctionAddress), nameof(AllocatedSize), nameof(FrameDepth), nameof(BufferCount), nameof(HasLayout))]
    private StackFrameLayout? _layout;

    [ObservableProperty]
    private string _functionName = "Stack frame";

    [ObservableProperty]
    private string _statusMessage = EmptyMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRegions), nameof(ShowStatusMessage))]
    private IReadOnlyList<StackFrameRow> _regions = [];

    public string FunctionAddress => Layout is { } layout ? $"0x{layout.FunctionAddress:X}" : string.Empty;
    public string AllocatedSize => Layout?.AllocatedBytes is { } size ? $"{size:N0} bytes" : "Dynamic / unknown";
    public string FrameDepth => Layout?.StackPointerOffset is { } sp ? $"{-((decimal)sp):N0} bytes" : "Unknown";
    public int BufferCount => Layout?.Regions.Count(region => region.Kind == StackRegionKind.Buffer) ?? 0;
    public bool HasLayout => Layout is not null;
    public bool HasRegions => Regions.Count > 0;
    public bool ShowStatusMessage => !HasRegions;

    public void ShowStatus(string message, string? functionName = null)
    {
        Layout = null;
        FunctionName = functionName ?? "Stack frame";
        StatusMessage = message;
    }

    partial void OnLayoutChanged(StackFrameLayout? value)
    {
        FunctionName = value?.FunctionName ?? "Stack frame";
        Regions = value?.Regions.Select(region => new StackFrameRow(region, value)).ToArray() ?? [];
        StatusMessage = value is null ? EmptyMessage : "No stack storage was recovered for this function.";
    }
}
