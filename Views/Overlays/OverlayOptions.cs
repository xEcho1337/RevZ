using System;
using Avalonia;
using Avalonia.Layout;

namespace RevZ.Views.Overlays;

public sealed record OverlayOptions
{
    public double MaxWidth { get; init; } = 620;
    public double MaxHeight { get; init; } = 500;
    public Thickness Margin { get; init; } = new(24);
    public Thickness Padding { get; init; }
    public CornerRadius CornerRadius { get; init; } = new(12);
    public string BackgroundResource { get; init; } = "Secondary";
    public string BorderResource { get; init; } = "BorderSubtle";
    public VerticalAlignment VerticalAlignment { get; init; } = VerticalAlignment.Center;
    public double BackdropOpacity { get; init; } = 0.6;
    public bool CanDismiss { get; init; } = true;
    public bool DismissOnBackdrop { get; init; } = true;
    public Action? FocusInitialControl { get; init; }
    public Action? Accept { get; init; }
    public Action? Dismiss { get; init; }
}
