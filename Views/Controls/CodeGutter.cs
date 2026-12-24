using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace RevZ.Views.Controls;

public sealed class CodeGutter : Control
{
    private int? _anchorLine;
    public CodeEditor? Editor { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Editor is not { ShowLineNumbers: true } editor)
            return default;
        var text = Format(editor.Document.LineCount.ToString(CultureInfo.InvariantCulture), editor);
        return new Size(text.Width + editor.LineNumbersMargin.Left + editor.LineNumbersMargin.Right, 0);
    }

    public override void Render(DrawingContext context)
    {
        if (Editor is not { ShowLineNumbers: true, Presenter: { } presenter } editor)
            return;
        var layout = presenter.TextLayout;
        var top = presenter.TranslatePoint(default, this)?.Y ?? 0;
        var firstOffset = layout.HitTestPoint(new Point(0, -top)).TextPosition;
        var firstLine = editor.Document.GetLineNumber(firstOffset);
        for (var number = firstLine; number <= editor.Document.LineCount; number++)
        {
            var rect = layout.HitTestTextPosition(editor.Document.GetLineOffset(number));
            if (rect.Top + top > Bounds.Height)
                break;
            if (rect.Bottom + top < 0)
                continue;
            var label = Format(number.ToString(CultureInfo.InvariantCulture), editor);
            context.DrawText(label, new Point(Bounds.Width - editor.LineNumbersMargin.Right
                - editor.LineNumbersMargin.Left - label.Width,
                top + rect.Top + (rect.Height - label.Height) / 2));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (Editor is not { } editor || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        editor.Focus();
        _anchorLine = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            ? editor.Document.GetLineNumber(editor.SelectionStart) : LineAt(e);
        SelectLines(LineAt(e));
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_anchorLine != null)
        {
            SelectLines(LineAt(e));
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_anchorLine != null)
        {
            _anchorLine = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => _anchorLine = null;

    private int LineAt(PointerEventArgs e)
    {
        var editor = Editor!;
        var position = e.GetPosition(editor.Presenter);
        var offset = editor.Presenter!.TextLayout.HitTestPoint(position).TextPosition;
        return editor.Document.GetLineNumber(offset);
    }

    private void SelectLines(int line)
    {
        var editor = Editor!;
        var start = editor.Document.GetLineOffset(System.Math.Min(_anchorLine!.Value, line));
        var last = System.Math.Max(_anchorLine.Value, line);
        var end = last < editor.Document.LineCount
            ? editor.Document.GetLineOffset(last + 1) : editor.Document.TextLength;
        if (line < _anchorLine.Value)
            editor.Select(end, start - end);
        else
            editor.Select(start, end - start);
    }

    private static FormattedText Format(string text, CodeEditor editor) => new(text,
        CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(editor.FontFamily, editor.FontStyle, editor.FontWeight, editor.FontStretch), editor.FontSize, Brushes.Gray);
}
