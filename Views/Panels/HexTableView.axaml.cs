using System;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Core.Hex;
using RevZ.Theme;
using RevZ.ViewModels.Panels.Hex;

namespace RevZ.Views.Panels;

public partial class HexTableView : UserControl
{
    public static readonly StyledProperty<bool> HeatmapProperty =
        AvaloniaProperty.Register<HexTableView, bool>(nameof(Heatmap));

    public static readonly StyledProperty<double> HexTextWidthProperty =
        AvaloniaProperty.Register<HexTableView, double>(nameof(HexTextWidth));
    public double HexTextWidth
    {
        get => GetValue(HexTextWidthProperty);
        private set => SetValue(HexTextWidthProperty, value);
    }

    private static double RowHeight => TextSizeManager.HexRowHeight;
    private readonly HexSelection _selection = new();
    private ScrollViewer? _scrollViewer;
    private int _bytesPerRow = 16;
    private bool _dragging;

    public event EventHandler? SelectionChanged;
    public HexDocument? Document { get; private set; }
    public int SelectionStart => _selection.Start;
    public int SelectionLength => Document is { Length: > 0 } ? _selection.End - _selection.Start + 1 : 0;
    public int Caret => _selection.Caret;
    public int FirstRow => (int)((_scrollViewer?.Offset.Y ?? 0) / RowHeight);
    private int PageRows => Math.Max(1, (int)(RowsList.Bounds.Height / RowHeight));
    public bool Heatmap
    {
        get => GetValue(HeatmapProperty);
        set => SetValue(HeatmapProperty, value);
    }

    public HexTableView()
    {
        InitializeComponent();
        RowsList.AddHandler(KeyDownEvent, RowsKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, BytePressed, RoutingStrategies.Tunnel);
        PointerMoved += DragSelection;
        PointerReleased += (_, e) =>
        {
            _dragging = false;
            e.Pointer.Capture(null);
        };
        PointerCaptureLost += (_, _) => _dragging = false;
        AttachedToVisualTree += (_, _) => TextSizeManager.Changed += OnTextSizeChanged;
        DetachedFromVisualTree += (_, _) => TextSizeManager.Changed -= OnTextSizeChanged;
        RebuildRows();
    }

    private void OnTextSizeChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var topOffset = FirstRow * _bytesPerRow;
            RebuildRows();
            if (Document is { Length: > 0 })
                RowsList.ScrollIntoView(topOffset / _bytesPerRow);
        }, DispatcherPriority.Loaded);
    }

    public void SetDocument(HexDocument? document)
    {
        Document = document;
        _selection.Anchor = _selection.Caret = 0;
        RebuildRows();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FocusTable() => RowsList.Focus();

    public void RefreshDocument(HexDocument document)
    {
        var offset = _scrollViewer?.Offset;
        Document = document;
        RebuildRows();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Dispatcher.UIThread.Post(() =>
        {
            if (_scrollViewer is not null && offset.HasValue)
                _scrollViewer.Offset = offset.Value;
        }, DispatcherPriority.Loaded);
    }

    public void SelectRange(int offset, int length = 1)
    {
        if (Document is not { Length: > 0 } document)
            return;

        _selection.Anchor = Math.Clamp(offset, 0, document.Length - 1);
        _selection.Caret = (int)Math.Min(document.Length - 1L, (long)_selection.Anchor + Math.Max(1, length) - 1);
        RefreshSelection();
        EnsureVisible(_selection.Anchor);
    }

    private void RebuildRows()
    {
        ColumnHeaders.Text = string.Join(' ', Enumerable.Range(0, _bytesPerRow).Select(i => i.ToString("X2")));

        if (_bytesPerRow == 16)
            ColumnHeaders.Text = ColumnHeaders.Text.Insert(24, " ");
        AsciiHeader.Width = _bytesPerRow * TextSizeManager.HexAsciiCharWidth;
        RowsList.ItemsSource = Document is null ? null : new HexRows(Document, _selection, _bytesPerRow);
        EmptyLabel.IsVisible = Document is not { Length: > 0 };
    }

    private void TableSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var columns = e.NewSize.Width >= 830 ? 16 : 8;

        if (columns == _bytesPerRow)
            return;

        var topOffset = FirstRow * _bytesPerRow;
        _bytesPerRow = columns;
        RebuildRows();
        Dispatcher.UIThread.Post(() =>
        {
            if (Document is { Length: > 0 })
                RowsList.ScrollIntoView(topOffset / _bytesPerRow);
        }, DispatcherPriority.Loaded);
    }

    private void RowsAttached(object? sender, VisualTreeAttachmentEventArgs e)
        => Dispatcher.UIThread.Post(() =>
            _scrollViewer = RowsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(), DispatcherPriority.Loaded);

    private void RowsDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _scrollViewer = null;
        _dragging = false;
    }

    private void RefreshSelection()
    {
        foreach (var container in RowsList.GetRealizedContainers())
        {
            if (container.DataContext is not HexRow row)
                continue;

            row.Refresh();
            foreach (var text in container.GetVisualDescendants().OfType<TextBlock>())
            {
                if (text.Classes.Contains("hex-values") || text.Classes.Contains("hex-ascii-values"))
                    UpdateTextSelection(text);
            }
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EnsureVisible(int offset)
    {
        var index = offset / _bytesPerRow;

        if (RowsList.ContainerFromIndex(index) is { } container &&
            container.TranslatePoint(default, RowsList) is { } position &&
            position.Y >= 0 && position.Y + container.Bounds.Height <= RowsList.Bounds.Height)
            return;

        RowsList.ScrollIntoView(index);
    }

    private void HeaderSizeChanged(object? sender, SizeChangedEventArgs e)
        => HexTextWidth = e.NewSize.Width;

    private void RowTextChanged(object? sender, EventArgs e)
    {
        if (sender is not TextBlock text || text.DataContext is not HexRow row)
            return;

        var ascii = text.Classes.Contains("hex-ascii-values");
        var inlines = new InlineCollection();
        var segment = new StringBuilder();
        string? segmentColor = null;
        for (var column = 0; column < row.Bytes.Length; column++)
        {
            var value = row.Bytes.Span[column];
            var printable = value is >= 32 and <= 126;
            var color = ascii ? printable ? "TextPrimary" : "TextMuted"
                : value == 0 ? "TextMuted" : printable ? "TextPrimary" : "CodeImmediate";

            if (segmentColor != color && segment.Length > 0)
            {
                inlines.Add(new Run(segment.ToString()) { Foreground = UiBrushes.Get(segmentColor!) });
                segment.Clear();
            }

            segmentColor = color;

            if (ascii)
                segment.Append(printable ? (char)value : '·');
            else
            {
                if (column > 0)
                    segment.Append(column == 8 ? "  " : " ");

                segment.Append(value.ToString("X2"));
            }
        }

        if (segment.Length > 0)
            inlines.Add(new Run(segment.ToString()) { Foreground = UiBrushes.Get(segmentColor!) });

        text.Inlines = inlines;
        UpdateTextSelection(text);
    }

    private void RowTextSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is TextBlock text)
            UpdateTextSelection(text);
    }

    private static void UpdateTextSelection(TextBlock text)
    {
        if (text.DataContext is not HexRow row || text.Parent is not Grid grid ||
            grid.Children.OfType<Border>().FirstOrDefault(b => b.Classes.Contains("hex-text-selection")) is not { } highlight)
            return;

        var ascii = text.Classes.Contains("hex-ascii-values");
        var start = ascii ? row.AsciiSelectionStart : row.HexSelectionStart;
        var end = ascii ? row.AsciiSelectionEnd : row.HexSelectionEnd;
        highlight.IsVisible = end > start;

        if (end <= start)
            return;

        var rectangle = text.TextLayout.HitTestTextRange(start, end - start).FirstOrDefault();
        highlight.Width = rectangle.Width;
        highlight.Margin = new Thickness(rectangle.X, 0, 0, 0);
    }

    private int HitByte(Visual? source, PointerEventArgs e)
    {
        var text = source?.GetSelfAndVisualAncestors().OfType<TextBlock>().Where(t => t.Classes.Contains("hex-values") || t.Classes.Contains("hex-ascii-values")).FirstOrDefault();

        if (text?.DataContext is not HexRow row)
            return -1;

        var point = e.GetPosition(text);

        if (point.X < 0 || point.Y < 0 || point.X > text.TextLayout.WidthIncludingTrailingWhitespace || point.Y > text.Bounds.Height)
            return -1;

        var index = text.TextLayout.HitTestPoint(point).TextPosition;
        var column = text.Classes.Contains("hex-ascii-values") ? index : (index - (index >= 24 ? 1 : 0)) / 3;
        return column >= 0 && column < row.Bytes.Length ? row.Offset + column : -1;
    }

    private void BytePressed(object? sender, PointerPressedEventArgs e)
    {
        var offset = HitByte(e.Source as Visual, e);

        if (offset < 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        FocusTable();

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            _selection.Anchor = offset;

        _selection.Caret = offset;
        _dragging = true;
        e.Pointer.Capture(this);
        RefreshSelection();
        e.Handled = true;
    }

    private void DragSelection(object? sender, PointerEventArgs e)
    {
        if (!_dragging)
            return;

        var point = e.GetPosition(RowsList);

        if (_scrollViewer is not null && (point.Y < 0 || point.Y > RowsList.Bounds.Height))
        {
            var direction = point.Y < 0 ? -1 : 1;
            _scrollViewer.Offset = _scrollViewer.Offset.WithY(_scrollViewer.Offset.Y + direction * RowHeight * 2);
        }

        var hit = RowsList.InputHitTest(point) as Visual;
        var offset = HitByte(hit, e);

        if (offset < 0 || offset == _selection.Caret)
            return;

        _selection.Caret = offset;
        RefreshSelection();
        e.Handled = true;
    }

    private void RowsKeyDown(object? sender, KeyEventArgs e)
    {
        if (Document is not { Length: > 0 } document)
            return;

        var command = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;

        if (command && e.Key == Key.A)
        {
            SelectRange(0, document.Length);
            e.Handled = true;
            return;
        }

        var caret = _selection.Caret;
        long next = e.Key switch
        {
            Key.Left => caret - 1L,
            Key.Right => caret + 1L,
            Key.Up => caret - (long)_bytesPerRow,
            Key.Down => caret + (long)_bytesPerRow,
            Key.PageUp => caret - (long)PageRows * _bytesPerRow,
            Key.PageDown => caret + (long)PageRows * _bytesPerRow,
            Key.Home => command ? 0 : caret / _bytesPerRow * _bytesPerRow,
            Key.End => command ? document.Length - 1 : Math.Min(document.Length - 1L, (caret / _bytesPerRow + 1L) * _bytesPerRow - 1),
            _ => -1
        };

        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End))
            return;

        _selection.Caret = (int)Math.Clamp(next, 0, document.Length - 1L);

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            _selection.Anchor = _selection.Caret;

        RefreshSelection();
        EnsureVisible(_selection.Caret);
        e.Handled = true;
    }
}
