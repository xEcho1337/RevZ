using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace RevZ.Views.Controls;

/// <summary>Paints the visible part of the native text layout, including selection and caret.</summary>
public sealed class CodeTextLayer : Control
{
    private readonly DispatcherTimer _caretTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _showCaret = true;
    public CodeEditor? Editor { get; set; }

    public CodeTextLayer() => _caretTimer.Tick += (_, _) =>
    {
        _showCaret = !_showCaret;
        InvalidateVisual();
    };

    public void Refresh(bool resetCaret = false)
    {
        if (resetCaret)
        {
            _showCaret = true;
            _caretTimer.Stop();
        }
        if (Editor?.IsFocused == true)
            _caretTimer.Start();
        else
            _caretTimer.Stop();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Editor is not { Presenter: { } presenter } editor)
            return;
        var layout = presenter.TextLayout;
        if (layout.TextLines.Count == 0)
            return;
        var origin = presenter.TranslatePoint(default, this) ?? default;
        var viewport = editor.Viewport;
        var visible = new Rect(viewport);
        using var clip = context.PushClip(visible);
        var start = Math.Min(editor.SelectionStart, editor.SelectionEnd);
        var length = editor.SelectionLength;
        if (presenter.ShowSelectionHighlight && length > 0 && editor.SelectionBrush is { } selectionBrush)
            foreach (var rect in layout.HitTestTextRange(start, length))
            {
                var translated = rect.Translate((Vector)origin);
                if (translated.Intersects(visible))
                    context.FillRectangle(selectionBrush, PixelRect.FromRect(translated, 1).ToRect(1));
            }

        var height = editor.LineHeight;
        var first = Math.Clamp((int)Math.Floor(-origin.Y / height), 0, layout.TextLines.Count - 1);
        for (var index = first; index < layout.TextLines.Count; index++)
        {
            var y = origin.Y + index * height;
            if (y > viewport.Height)
                break;
            layout.TextLines[index].Draw(context, new Point(origin.X, y));
        }

        if (editor.IsFocused && _showCaret && length == 0)
        {
            var caret = layout.HitTestTextPosition(editor.CaretIndex).Translate((Vector)origin);
            var x = Math.Round(caret.Left) + 0.5;
            context.DrawLine(new Pen(editor.CaretBrush ?? editor.Foreground, 1),
                new Point(x, caret.Top), new Point(x, caret.Bottom));
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _caretTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}
