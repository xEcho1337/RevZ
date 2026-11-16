using System;
using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;

namespace RevZ.Views.Controls;

public sealed class ModernSlider : RangeBase
{
    private const double TrackHeight = 25;
    private const double ThumbRadius = 20;
    private const double Padding = 2;

    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.Parse("#4A4F5B"));
    private static readonly IBrush ThumbBrush = new SolidColorBrush(Colors.White);
    private static readonly Pen ThumbPen = new(new SolidColorBrush(Color.Parse("#E5E7EB")), 1);
    private static readonly IBrush FillBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.Parse("#287BFF"), 0),
            new GradientStop(Color.Parse("#6656F2"), 0.55),
            new GradientStop(Color.Parse("#A35BEE"), 1)
        ]
    };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ValueProperty
            || change.Property == MinimumProperty
            || change.Property == MaximumProperty)
            InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled)
            return;

        Focus();
        UpdateValue(e.GetPosition(this).X);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!ReferenceEquals(e.Pointer.Captured, this))
            return;

        UpdateValue(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!ReferenceEquals(e.Pointer.Captured, this))
            return;

        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var step = (Maximum - Minimum) / 10;
        var newValue = e.Key switch
        {
            Key.Left or Key.Down => Value - step,
            Key.Right or Key.Up => Value + step,
            Key.Home => Minimum,
            Key.End => Maximum,
            _ => double.NaN
        };

        if (!double.IsNaN(newValue))
        {
            Value = Math.Clamp(newValue, Minimum, Maximum);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var (left, right) = GetTrackBounds();
        var width = right - left;
        if (width <= 0 || Bounds.Height <= 0)
            return;

        var halfRadius = ThumbRadius / 2;
        var trackLeft = left - halfRadius - Padding;
        var trackTop = (Bounds.Height - TrackHeight) / 2;
        var trackWidth = ThumbRadius + Padding;

        var track = new Rect(trackLeft, trackTop, width + trackWidth, TrackHeight);
        var radius = 4;
        context.DrawRectangle(TrackBrush, null, track, radius, radius);

        var ratio = GetRatio();
        var filledWidth = width * ratio;
        if (filledWidth >= 0)
        {
            using (context.PushClip(new RoundedRect(track, radius)))
                context.DrawRectangle(FillBrush, null, new Rect(trackLeft, trackTop, filledWidth + trackWidth, TrackHeight));
        }

        var thumbX = left + filledWidth;
        var thumbY = Bounds.Height / 2;
        var thumbRect = new Rect(thumbX - halfRadius, thumbY - halfRadius,
            ThumbRadius, ThumbRadius);
        // context.DrawEllipse(ThumbBrush, ThumbPen, new Point(thumbX, Bounds.Height / 2), ThumbRadius, ThumbRadius);
        using (context.PushClip(new RoundedRect(thumbRect, radius)))
            context.DrawRectangle(ThumbBrush, ThumbPen, thumbRect);
    }

    private double GetRatio()
    {
        var range = Maximum - Minimum;
        if (range <= 0)
            return 0;

        return Math.Clamp((Value - Minimum) / range, 0, 1);
    }

    private (double Left, double Right) GetTrackBounds()
    {
        var margin = ThumbRadius;
        return (margin, Math.Max(margin, Bounds.Width - margin));
    }

    private void UpdateValue(double x)
    {
        var (left, right) = GetTrackBounds();
        var width = right - left;
        if (width <= 0)
            return;

        var ratio = Math.Clamp((x - left) / width, 0, 1);
        Value = Minimum + ratio * (Maximum - Minimum);
    }
}
