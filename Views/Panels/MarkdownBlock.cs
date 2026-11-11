using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using RevZ.Theme;

namespace RevZ.Views.Panels;

/// <summary>Small native Avalonia Markdown renderer used for assistant messages.</summary>
public sealed class MarkdownBlock : UserControl
{
    private static readonly FontFamily NormalFont =
        new("avares://RevZ/Assets/Fonts/Normal/GoogleSans-Regular.ttf#Google Sans");
    private static readonly FontFamily CodeFont =
        new("avares://RevZ/Assets/Fonts/Code/JetBrainsMono-Regular.ttf#JetBrains Mono");

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<MarkdownBlock, string?>(nameof(Text));
    public static readonly StyledProperty<TextWrapping> TextWrappingProperty =
        AvaloniaProperty.Register<MarkdownBlock, TextWrapping>(nameof(TextWrapping), TextWrapping.NoWrap);
    public static readonly StyledProperty<IBrush?> SelectionBrushProperty =
        AvaloniaProperty.Register<MarkdownBlock, IBrush?>(nameof(SelectionBrush));

    private readonly StackPanel _content;

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public TextWrapping TextWrapping { get => GetValue(TextWrappingProperty); set => SetValue(TextWrappingProperty, value); }
    public IBrush? SelectionBrush { get => GetValue(SelectionBrushProperty); set => SetValue(SelectionBrushProperty, value); }

    public MarkdownBlock()
    {
        _content = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Stretch };
        Content = _content;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == TextWrappingProperty || change.Property == SelectionBrushProperty)
            Render(Text ?? string.Empty);
    }

    private void Render(string markdown)
    {
        _content.Children.Clear();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inCodeBlock = false;

        for (var index = 0; index < lines.Length; index++)
        {
            if (!inCodeBlock && TryReadTable(lines, index, out var tableEnd, out var table))
            {
                AddTable(table);
                index = tableEnd - 1;
                continue;
            }

            var line = lines[index];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCodeBlock = !inCodeBlock;
                continue;
            }
            if (inCodeBlock)
            {
                AddCodeLine(line);
                continue;
            }

            var heading = Regex.Match(line, "^(#{1,6})\\s+(.*)$");
            var bullet = Regex.Match(line, @"^\s*[-*]\s+(.*)$");

            if (heading.Success)
            {
                // Regex only matches up to Length 6, this should never overflow.
                var sizes = new[] { 20, 18, 17, 16, 15, 14 };
                var fontSize = sizes[heading.Groups[1].Length - 1];
                AddInlineLine(heading.Groups[2].Value, true, fontSize);
            }
            else if (bullet.Success)
                AddInlineLine("• " + bullet.Groups[1].Value, false, 0);
            else if (line.Length == 0)
                _content.Children.Add(new Border { Height = 5 });
            else
                AddInlineLine(line, false, 0);
        }
    }

    private SelectableTextBlock CreateTextBlock(double fontSize = 14, FontFamily? font = null, FontWeight? weight = null)
        => new()
        {
            TextWrapping = TextWrapping,
            Foreground = Foreground ?? UiBrushes.Get("TextPrimary"),
            SelectionBrush = SelectionBrush ?? UiBrushes.Get("SelectionAssistant"),
            FontFamily = font ?? NormalFont,
            FontSize = fontSize,
            FontWeight = weight ?? FontWeight.Normal,
            IsHitTestVisible = true
        };

    private void AddInlineLine(string text, bool heading, double size)
    {
        var block = CreateTextBlock(size > 0 ? size : 14, weight: heading ? FontWeight.Bold : FontWeight.Normal);
        AddInlineRuns(block, text, heading, size);
        _content.Children.Add(block);
    }

    private void AddCodeLine(string text)
    {
        var block = CreateTextBlock(14, CodeFont);
        AddCodeRuns(block, text);
        _content.Children.Add(block);
    }

    private static void AddCodeRun(SelectableTextBlock block, string text, string color)
    {
        if (text.Length == 0) return;
        block.Inlines?.Add(new Run(text) { FontFamily = CodeFont, FontSize = 12, Foreground = Brush.Parse(color) });
    }

    private void AddCodeRuns(SelectableTextBlock block, string text)
    {
        var theme = ThemeManager.UiTheme;
        const string tokenPattern =
            @"//.*|/\*.*?\*/|""(?:\\.|[^""])*""|'(?:\\.|[^'])*'|\b(?:return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof|class|namespace|using|public|private|protected|static|const|new|var|void|int|char|short|long|float|double|bool|true|false|null)\b|\b(?:0x[0-9a-fA-F]+|\d+)\b|\b[A-Za-z_][A-Za-z0-9_]*(?=\s*\()";
        var cursor = 0;
        foreach (Match match in Regex.Matches(text, tokenPattern))
        {
            AddCodeRun(block, text[cursor..match.Index], theme.Default);
            var token = match.Value;
            var color = token.StartsWith("//", StringComparison.Ordinal) || token.StartsWith("/*", StringComparison.Ordinal)
                ? theme.Comments
                : token.StartsWith('"') || token.StartsWith('\'') ? theme.Strings
                : Regex.IsMatch(token, @"^(return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof|class|namespace|using|public|private|protected|static|const|new|var)$") ? theme.Keywords
                : Regex.IsMatch(token, @"^(void|int|char|short|long|float|double|bool|true|false|null)$") ? theme.Types
                : Regex.IsMatch(token, @"^(0x[0-9a-fA-F]+|\d+)$") ? theme.Numbers
                : theme.FunctionCalls;
            AddCodeRun(block, token, color);
            cursor = match.Index + match.Length;
        }
        AddCodeRun(block, text[cursor..], theme.Default);
    }

    private void AddInlineRuns(SelectableTextBlock block, string text, bool heading, double size)
    {
        var matches = Regex.Matches(text, @"(\*\*|`)(.+?)(\1)");
        var cursor = 0;
        foreach (Match match in matches)
        {
            AddRun(block, text[cursor..match.Index], heading, size, false);
            var marker = match.Groups[1].Value;
            AddRun(block, match.Groups[2].Value, heading, size, marker == "**", marker == "`");
            cursor = match.Index + match.Length;
        }
        AddRun(block, text[cursor..], heading, size, false);
    }

    private static void AddRun(SelectableTextBlock block, string text, bool heading, double size, bool bold, bool code = false)
    {
        if (text.Length == 0) return;
        block.Inlines?.Add(new Run(text)
        {
            FontWeight = bold || heading ? FontWeight.Bold : FontWeight.Normal,
            FontSize = size > 0 ? size : 13,
            FontFamily = code ? CodeFont : NormalFont,
            Foreground = code ? UiBrushes.Get("CodeInline") : UiBrushes.Get("TextPrimary")
        });
    }

    private sealed record MarkdownTable(IReadOnlyList<string[]> Rows, IReadOnlyList<TableAlignment> Alignments);
    private enum TableAlignment { Left, Center, Right }

    private void AddTable(MarkdownTable table)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        for (var column = 0; column < table.Rows[0].Length; column++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        for (var row = 0; row < table.Rows.Count; row++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (var row = 0; row < table.Rows.Count; row++)
        {
            for (var column = 0; column < table.Rows[row].Length; column++)
            {
                var isHeader = row == 0;
                var cell = new Border
                {
                    Background = isHeader ? UiBrushes.Get("SurfaceElevated") : Brushes.Transparent,
                    BorderBrush = UiBrushes.Get("BorderSubtle"),
                    BorderThickness = new Thickness(
                        0,
                        0,
                        column < table.Rows[row].Length - 1 ? 1 : 0,
                        row < table.Rows.Count - 1 ? 1 : 0),
                    Padding = new Thickness(10, 7)
                };
                var text = CreateTextBlock(13, NormalFont, isHeader ? FontWeight.SemiBold : FontWeight.Normal);
                text.Text = CleanTableCell(table.Rows[row][column]);
                text.TextAlignment = table.Alignments[column] switch
                {
                    TableAlignment.Center => TextAlignment.Center,
                    TableAlignment.Right => TextAlignment.Right,
                    _ => TextAlignment.Left
                };
                cell.Child = text;
                Grid.SetColumn(cell, column);
                Grid.SetRow(cell, row);
                grid.Children.Add(cell);
            }
        }

        _content.Children.Add(new Border
        {
            Margin = new Thickness(0, 5),
            BorderBrush = UiBrushes.Get("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Child = grid
        });
    }

    private static string CleanTableCell(string value) => Regex.Replace(value, @"(\*\*|`)", string.Empty).Trim();

    private static bool TryReadTable(string[] lines, int start, out int end, out MarkdownTable table)
    {
        end = start;
        table = new MarkdownTable([], []);
        if (start + 1 >= lines.Length || !TrySplitTableRow(lines[start], out var header)) return false;
        if (!TrySplitTableRow(lines[start + 1], out var separator) || separator.Length != header.Length ||
            separator.Any(cell => !Regex.IsMatch(cell.Trim(), @"^:?-{3,}:?$"))) return false;

        var rows = new List<string[]> { header };
        var index = start + 2;
        while (index < lines.Length && TrySplitTableRow(lines[index], out var row))
        {
            if (row.Length != header.Length) break;
            rows.Add(row);
            index++;
        }
        end = index;
        table = new MarkdownTable(rows, separator.Select(ParseAlignment).ToArray());
        return true;
    }

    private static bool TrySplitTableRow(string line, out string[] cells)
    {
        cells = [];
        var trimmed = line.Trim();
        if (!trimmed.Contains('|', StringComparison.Ordinal)) return false;
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|')) trimmed = trimmed[..^1];

        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        var escaped = false;
        foreach (var character in trimmed)
        {
            if (character == '|' && !escaped)
            {
                parts.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }
            if (character == '\\' && !escaped) { escaped = true; continue; }
            current.Append(character);
            escaped = false;
        }
        parts.Add(current.ToString().Trim());
        cells = parts.ToArray();
        return cells.Length > 0;
    }

    private static TableAlignment ParseAlignment(string separator)
        => (separator.Trim().StartsWith(':'), separator.Trim().EndsWith(':')) switch
        {
            (true, true) => TableAlignment.Center,
            (false, true) => TableAlignment.Right,
            _ => TableAlignment.Left
        };
}
