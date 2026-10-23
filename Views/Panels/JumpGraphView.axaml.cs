using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Revbro.Core;

namespace Revbro.Views.Panels;

/// <summary>
/// Gutter that draws the jump arrows of the disassembly next to the list.
///
/// Arrows are drawn in the control's own coordinate space and positioned through an anchor:
/// <see cref="DisassemblyView"/> reports the measured position of a visible row and every other
/// row is located relative to it. This keeps the arrows glued to the lines while scrolling and
/// still allows targets that are outside the viewport to be reached.
/// </summary>
public partial class JumpGraphView : UserControl
{
    private const double LaneWidth = 8.0;
    private const double RightPadding = 2.0;
    private const double ArrowHeadLength = 7.0;
    private const double ArrowHeadHalfWidth = 3.5;
    private const double LaneInnerMargin = 3.0;
    private const double SourceDotRadius = 2.5;
    private const double DefaultDesiredWidth = 38.0;

    private static readonly IBrush UnconditionalBrush = new SolidColorBrush(Color.Parse("#569CD6"));
    private static readonly IBrush ForwardBrush = new SolidColorBrush(Color.Parse("#4EC9B0"));
    private static readonly IBrush BackwardBrush = new SolidColorBrush(Color.Parse("#CE625F"));

    private static readonly Pen UnconditionalPen = new(UnconditionalBrush, 1.5);
    private static readonly Pen ForwardPen = new(ForwardBrush, 1.5);
    private static readonly Pen BackwardPen = new(BackwardBrush, 1.5);

    private static readonly Geometry RightHead = CreateHead();

    private static readonly Dictionary<Type, double> DefaultRowHeights = new()
    {
        [typeof(InstructionEntry)] = 20.0,
        [typeof(FunctionEntry)] = 50.0,
        [typeof(CommentEntry)] = 50.0,
        [typeof(LabelEntry)] = 50.0,
        [typeof(DataEntry)] = 20.0,
        [typeof(PaddingEntry)] = 20.0,
    };

    private readonly Dictionary<Type, double> _rowHeights = [];

    private IReadOnlyList<DisassemblyEntry>? _entries;
    private List<JumpRegion>? _regions;
    private double[]? _rowTops;
    private bool _layoutDirty;

    private int _anchorIndex = -1;
    private double _anchorTop;

    public JumpGraphView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Replaces the entries the graph is built from. Called whenever the disassembly changes.
    /// </summary>
    public void SetItems(IReadOnlyList<DisassemblyEntry> entries)
    {
        _entries = entries;
        _regions = JumpArrowBuilder.Build(entries);
        _layoutDirty = true;
        ClearAnchor();
    }

    /// <summary>
    /// Reports the real height of a realized row so that estimated rows converge to the layout.
    /// </summary>
    public void RecordRowHeight(DisassemblyEntry entry, double height)
    {
        if (height is < 6 or > 400) return;

        var type = entry.GetType();
        if (_rowHeights.TryGetValue(type, out var known) && Math.Abs(known - height) < 0.5)
            return;

        _rowHeights[type] = height;
        _layoutDirty = true;
    }

    /// <summary>
    /// Anchors the graph to a row currently visible in the disassembly list.
    /// </summary>
    public void SetAnchor(int index, double top)
    {
        if (index == _anchorIndex && Math.Abs(top - _anchorTop) < 0.1)
            return;

        _anchorIndex = index;
        _anchorTop = top;
        InvalidateVisual();
    }

    public void ClearAnchor()
    {
        if (_anchorIndex < 0) return;

        _anchorIndex = -1;
        InvalidateVisual();
    }

    /// <summary>
    /// Returns the rows reached by the jump at <paramref name="sourceIndex"/>.
    /// </summary>
    public IEnumerable<int> GetTargetIndices(int sourceIndex)
    {
        if (_regions == null)
            yield break;

        foreach (var region in _regions)
        {
            if (sourceIndex < region.StartIndex || sourceIndex > region.EndIndex)
                continue;

            foreach (var arrow in region.Arrows)
            {
                if (arrow.SourceIndex == sourceIndex)
                    yield return arrow.TargetIndex;
            }

            yield break;
        }
    }

    /// <summary>
    /// The gutter starts at a fixed width but can then be resized with the splitter.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        base.MeasureOverride(availableSize);
        return new Size(DefaultDesiredWidth, 0);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == BoundsProperty)
            InvalidateVisual();
    }

    private static Geometry CreateHead()
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(new Point(0, 0), true);
        context.LineTo(new Point(-ArrowHeadLength, -ArrowHeadHalfWidth));
        context.LineTo(new Point(-ArrowHeadLength, ArrowHeadHalfWidth));
        context.EndFigure(true);

        return geometry;
    }

    private double RowHeight(DisassemblyEntry entry)
    {
        return _rowHeights.TryGetValue(entry.GetType(), out var height)
            ? height
            : DefaultRowHeights.GetValueOrDefault(entry.GetType(), DefaultRowHeights[typeof(InstructionEntry)]);
    }

    private void EnsureLayout()
    {
        if (!_layoutDirty || _entries == null) return;

        var tops = new double[_entries.Count];
        var y = 0.0;

        for (var i = 0; i < _entries.Count; i++)
        {
            tops[i] = y;
            y += RowHeight(_entries[i]);
        }

        _rowTops = tops;
        _layoutDirty = false;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (_entries == null || _regions == null || _anchorIndex < 0 || _anchorIndex >= _entries.Count)
            return;

        EnsureLayout();

        var entries = _entries;
        var rowTops = _rowTops;
        if (rowTops == null) return;

        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width < 8 || height <= 0) return;

        var laneOrigin = Math.Max(2, width - RightPadding - ArrowHeadLength - LaneInnerMargin);
        var laneCapacity = Math.Max(1, 1 + (int)((laneOrigin - 2) / LaneWidth));
        var anchorOffset = rowTops[_anchorIndex];

        var margin = ArrowHeadLength + 6;
        var topLimit = -margin;
        var bottomLimit = height + margin;

        double RowTop(int index) => _anchorTop + (rowTops[index] - anchorOffset);
        double RowMiddle(int index) => RowTop(index) + RowHeight(entries[index]) / 2;

        var visibleArrows = new List<(JumpArrow Arrow, double SourceY, double TargetY)>();

        foreach (var region in _regions)
        {
            var regionTop = RowTop(region.StartIndex);
            var regionBottom = RowTop(region.EndIndex) + RowHeight(entries[region.EndIndex]);
            if (regionBottom < topLimit || regionTop > bottomLimit) continue;

            foreach (var arrow in region.Arrows)
            {
                var sourceY = RowMiddle(arrow.SourceIndex);
                var targetY = RowMiddle(arrow.TargetIndex);

                if (Math.Max(sourceY, targetY) < topLimit || Math.Min(sourceY, targetY) > bottomLimit)
                    continue;

                visibleArrows.Add((arrow, sourceY, targetY));
            }
        }

        // Shafts first, then heads, so connectors never cover the arrow tips.
        foreach (var (arrow, sourceY, targetY) in visibleArrows)
            DrawShaft(context, arrow, sourceY, targetY, width, laneCapacity);

        foreach (var (arrow, _, targetY) in visibleArrows)
            DrawHead(context, arrow, targetY, width);
    }

    private static Pen GetPen(JumpArrow arrow)
    {
        return arrow.Unconditional ? UnconditionalPen : arrow.Backward ? BackwardPen : ForwardPen;
    }

    private static double GetLaneX(double width, int lane, int laneCapacity)
    {
        var clamped = Math.Min(lane, laneCapacity - 1);
        var x = width - RightPadding - ArrowHeadLength - LaneInnerMargin - clamped * LaneWidth;
        return Math.Max(2, x);
    }

    private static void DrawShaft(
        DrawingContext context,
        JumpArrow arrow,
        double sourceY,
        double targetY,
        double width,
        int laneCapacity)
    {
        var pen = GetPen(arrow);
        var brush = pen.Brush ?? Brushes.White;

        var laneX = GetLaneX(width, arrow.Lane, laneCapacity);
        var edgeX = width - RightPadding;

        // Stub from the source row into the gutter.
        context.DrawLine(pen, new Point(laneX, sourceY), new Point(edgeX, sourceY));

        // Travel along the gutter.
        context.DrawLine(pen, new Point(laneX, sourceY), new Point(laneX, targetY));

        // Stub from the gutter to the destination row (the head is drawn on top).
        context.DrawLine(pen, new Point(laneX, targetY), new Point(edgeX - ArrowHeadLength, targetY));

        // Dot marking where the jump originates.
        context.DrawEllipse(brush, null, new Point(laneX, sourceY), SourceDotRadius, SourceDotRadius);
    }

    private static void DrawHead(DrawingContext context, JumpArrow arrow, double targetY, double width)
    {
        var brush = GetPen(arrow).Brush ?? Brushes.White;

        using (context.PushTransform(Matrix.CreateTranslation(width - RightPadding, targetY)))
        {
            context.DrawGeometry(brush, null, RightHead);
        }
    }
}
