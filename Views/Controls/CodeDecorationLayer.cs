using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using RevZ.Theme;

namespace RevZ.Views.Controls;

public sealed class CodeDecorationLayer : Control
{
    public CodeEditor? Editor { get; set; }

    public override void Render(DrawingContext context)
    {
        if (Editor is not { Presenter: { } presenter } editor || editor.Highlights.Count == 0)
            return;
        var origin = presenter.TranslatePoint(default, this) ?? default;
        using var clip = context.PushClip(new Rect(editor.Viewport));
        foreach (var highlight in editor.Highlights)
        {
            var pen = new Pen(UiBrushes.Get(highlight.IsPrimary
                ? highlight.IsValid ? "Accent" : "Danger" : "BorderSubtle"), 1);
            var fill = highlight.IsPrimary ? null : UiBrushes.Get("HighlightSubtle");
            foreach (var rect in presenter.TextLayout.HitTestTextRange(highlight.Offset, highlight.Length))
                context.DrawRectangle(fill, pen, rect.Translate((Vector)origin), 3, 3);
        }
    }
}
