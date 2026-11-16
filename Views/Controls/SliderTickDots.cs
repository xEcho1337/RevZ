using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace RevZ.Views.Controls;

/// <summary>Draws one dot for each discrete slider position.</summary>
public sealed class SliderTickDots : Control
{
    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<SliderTickDots, double>(nameof(Maximum));
    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<SliderTickDots, IBrush?>(nameof(Fill));

    static SliderTickDots() => AffectsRender<SliderTickDots>(MaximumProperty, FillProperty);

    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var steps = (int)Math.Round(Maximum);
        if (steps < 1)
            return;
        for (var index = 0; index <= steps; index++)
            context.DrawEllipse(Fill, null, new Point(Bounds.Width * index / steps, Bounds.Height / 2), 1.5, 1.5);
    }
}
