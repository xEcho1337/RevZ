using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using RevZ.Theme;
using SvgControl = Avalonia.Svg.Skia.Svg;

namespace RevZ.Views.Panels;

/// <summary>Small native Avalonia Markdown renderer used for assistant messages.</summary>
public sealed class MarkdownBlock : UserControl
{
    private static readonly FontFamily NormalFont =
        new("avares://RevZ/Assets/Fonts/Normal#Google Sans");
    private static readonly FontFamily CodeFont =
        new("avares://RevZ/Assets/Fonts/Code#JetBrains Mono");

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

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            var fence = Regex.Match(line, @"^\s*(`{3,}|~{3,})(.*)$");
            if (fence.Success)
            {
                var delimiter = fence.Groups[1].Value;
                var info = fence.Groups[2].Value.Trim();
                var language = info.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                var codeLines = new List<string>();
                for (index++; index < lines.Length; index++)
                {
                    var closing = lines[index].Trim();
                    if (closing.Length >= delimiter.Length && closing.All(character => character == delimiter[0]))
                        break;

                    codeLines.Add(lines[index]);
                }

                AddCodeBlock(string.Join('\n', codeLines), language);
                continue;
            }

            if (TryReadTable(lines, index, out var tableEnd, out var table))
            {
                AddTable(table);
                index = tableEnd - 1;
                continue;
            }

            if (Regex.IsMatch(line, @"^ {0,3}(?:-[ \t]*){3,}$"))
            {
                _content.Children.Add(new Border
                {
                    Classes = { "markdown-rule" },
                    Height = 1,
                    Margin = new Thickness(0, 8),
                    Background = UiBrushes.Get("BorderSubtle"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsHitTestVisible = false
                });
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

    private void AddCodeBlock(string text, string? language)
    {
        var block = CreateTextBlock(12, CodeFont);
        block.Classes.Add("markdown-code-text");
        block.TextWrapping = TextWrapping.NoWrap;
        block.MinHeight = 18;
        AddCodeRuns(block, text);
        var content = new StackPanel();
        if (!string.IsNullOrEmpty(language))
        {
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            header.Children.Add(new TextBlock
            {
                Text = language,
                FontFamily = NormalFont,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = UiBrushes.Get("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Center
            });
            var copy = new Button
            {
                Classes = { "copy-button" },
                VerticalAlignment = VerticalAlignment.Center,
                Content = new Panel
                {
                    Children =
                    {
                        CreateCopyIcon("copy.svg", "icon-copy"),
                        CreateCopyIcon("checkmark.svg", "icon-check")
                    }
                }
            };
            ToolTip.SetTip(copy, "Copy code");
            AutomationProperties.SetName(copy, "Copy code");
            copy.Click += async (_, e) =>
            {
                var clipboard = TopLevel.GetTopLevel(copy)?.Clipboard;
                if (clipboard == null || copy.Classes.Contains("copied"))
                    return;

                try
                {
                    await clipboard.SetTextAsync(text);
                }
                catch
                {
                    return;
                }

                e.Handled = true;
                copy.Classes.Add("copied");
                await Task.Delay(1000);
                copy.Classes.Remove("copied");
            };
            Grid.SetColumn(copy, 1);
            header.Children.Add(copy);
            content.Children.Add(new Border
            {
                Background = UiBrushes.Get("SurfaceHover"),
                BorderBrush = UiBrushes.Get("BorderSubtle"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(12, 4),
                Child = header
            });
        }

        content.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(12, 10), Child = block }
        });
        _content.Children.Add(new Border
        {
            Classes = { "markdown-code-block" },
            Background = UiBrushes.Get("SurfaceElevated"),
            BorderBrush = UiBrushes.Get("BorderSubtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Margin = new Thickness(0, 6),
            Child = content
        });
    }

    private static Viewbox CreateCopyIcon(string fileName, string className)
        => new()
        {
            Classes = { className },
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            Child = new SvgControl(new Uri("avares://RevZ/")) { Path = $"/Assets/Icons/new/{fileName}" }
        };

    private static void AddCodeRun(SelectableTextBlock block, string text, string color)
    {
        if (text.Length == 0) return;
        block.Inlines?.Add(new Run(text) { FontFamily = CodeFont, FontSize = 12, Foreground = Brush.Parse(color) });
    }

    private void AddCodeRuns(SelectableTextBlock block, string text)
    {
        var theme = ThemeManager.SyntaxTheme;
        const string tokenPattern =
            @"//[^\n]*|/\*[\s\S]*?\*/|""(?:\\.|[^""])*""|'(?:\\.|[^'])*'|\b(?:return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof|class|namespace|using|public|private|protected|static|const|new|var|void|int|char|short|long|float|double|bool|true|false|null)\b|\b(?:0x[0-9a-fA-F]+|\d+)\b|\b[A-Za-z_][A-Za-z0-9_]*(?=\s*\()";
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

    private void AddInlineRuns(SelectableTextBlock block, string text, bool heading, double size, bool bold = false)
    {
        var plainStart = 0;
        var cursor = 0;
        while (cursor < text.Length)
        {
            if (text[cursor] == '`')
            {
                var length = BacktickCount(text, cursor);
                var end = FindCodeEnd(text, cursor + length, length);
                if (end >= 0)
                {
                    AddRun(block, text[plainStart..cursor], heading, size, bold);
                    AddRun(block, text[(cursor + length)..end], heading, size, bold, code: true);
                    cursor = end + length;
                    plainStart = cursor;
                    continue;
                }

                cursor += length;
                continue;
            }

            if (!bold && text.AsSpan(cursor).StartsWith("**", StringComparison.Ordinal))
            {
                var end = FindBoldEnd(text, cursor + 2);
                if (end >= 0)
                {
                    AddRun(block, text[plainStart..cursor], heading, size, false);
                    AddInlineRuns(block, text[(cursor + 2)..end], heading, size, bold: true);
                    cursor = end + 2;
                    plainStart = cursor;
                    continue;
                }
            }

            cursor++;
        }
        AddRun(block, text[plainStart..], heading, size, bold);
    }

    private static int BacktickCount(string text, int start)
    {
        var end = start + 1;
        while (end < text.Length && text[end] == '`')
            end++;
        return end - start;
    }

    private static int FindCodeEnd(string text, int start, int length)
    {
        for (var index = text.IndexOf('`', start); index >= 0; index = text.IndexOf('`', index))
        {
            var count = BacktickCount(text, index);
            if (count == length)
                return index;
            index += count;
        }
        return -1;
    }

    private static int FindBoldEnd(string text, int start)
    {
        for (var index = start; index < text.Length - 1; index++)
        {
            if (text[index] == '`')
            {
                var count = BacktickCount(text, index);
                var end = FindCodeEnd(text, index + count, count);
                index = end >= 0 ? end + count - 1 : index + count - 1;
            }
            else if (text[index] == '*' && text[index + 1] == '*')
                return index;
        }
        return -1;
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
                AddInlineRuns(text, table.Rows[row][column], isHeader, 13);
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
