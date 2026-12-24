using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Media.TextFormatting.Unicode;
using Avalonia.Utilities;
using RevZ.Theme;

namespace RevZ.Views.Controls;

public sealed class CodeTextPresenter : TextPresenter
{
    private Size _constraint = Size.Infinity;
    private bool _measured;
    private string? _coloredText;
    private IReadOnlyList<ValueSpan<IBrush>> _colors = [];

    public void RefreshSyntax()
    {
        _coloredText = null;
        InvalidateTextLayout();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var unchanged = _measured && _constraint == availableSize;
        _measured = true;
        _constraint = availableSize;
        if (unchanged)
            return new Size(TextLayout.WidthIncludingTrailingWhitespace, TextLayout.Height);
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (TextWrapping == TextWrapping.NoWrap)
            return finalSize.WithWidth(Math.Max(finalSize.Width, Math.Ceiling(TextLayout.WidthIncludingTrailingWhitespace)));
        _constraint = new Size(finalSize.Width, double.PositiveInfinity);
        return base.ArrangeOverride(finalSize);
    }

    protected override TextLayout CreateTextLayout()
    {
        // Let Avalonia display composition text and its underline until the IME commits it.
        if (!string.IsNullOrEmpty(PreeditText))
            return base.CreateTextLayout();

        var text = Text ?? string.Empty;
        if (_coloredText != text)
        {
            _colors = new DecompilerColorizer().Colorize(text);
            _coloredText = text;
        }

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var runs = new List<ValueSpan<TextRunProperties>>(_colors.Count);
        foreach (var color in _colors)
            runs.Add(new ValueSpan<TextRunProperties>(color.Start, color.Length,
                new GenericTextRunProperties(typeface, FontSize, foregroundBrush: color.Value, fontFeatures: FontFeatures)));

        var defaults = new GenericTextRunProperties(typeface, FontSize, foregroundBrush: Foreground, fontFeatures: FontFeatures);
        var paragraph = new GenericTextParagraphProperties(FlowDirection, TextAlignment, false, false,
            defaults, TextWrapping, LineHeight, 0, LetterSpacing);
        return new TextLayout(new CodeTextSource(text, runs), paragraph,
            maxWidth: _constraint.Width > 0 ? _constraint.Width : double.PositiveInfinity);
    }

    // The standard styled string source scans all preceding overrides for every run.
    // Code has many non-overlapping runs, so look them up directly instead.
    private sealed class CodeTextSource(string text, IReadOnlyList<ValueSpan<TextRunProperties>> runs) : ITextSource
    {
        public TextRun? GetTextRun(int textSourceIndex)
        {
            if (textSourceIndex >= text.Length)
                return null;
            var low = 0;
            var high = runs.Count - 1;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (runs[middle].Start + runs[middle].Length <= textSourceIndex)
                    low = middle + 1;
                else
                    high = middle;
            }
            var run = runs[low];
            var requestedLength = run.Start + run.Length - textSourceIndex;
            var graphemes = new GraphemeEnumerator(text.AsSpan(textSourceIndex));
            var length = 0;
            while (graphemes.MoveNext(out var grapheme))
            {
                length += grapheme.Length;
                if (length >= requestedLength)
                    break;
            }
            return new TextCharacters(text.AsMemory(textSourceIndex, length), run.Value);
        }
    }
}
