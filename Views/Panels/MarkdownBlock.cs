using System;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using RevZ.Theme;

namespace RevZ.Views.Panels;

public sealed class MarkdownBlock : SelectableTextBlock
{
    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ThemeManager.ThemeChanged -= OnThemeChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }
    
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
            Render(change.NewValue as string ?? string.Empty);
    }

    private void OnThemeChanged()
    {
        Render(Text ?? string.Empty);
    }

    private void Render(string markdown)
    {
        Inlines?.Clear();
        
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inCodeBlock = false;
        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0) Inlines?.Add(new LineBreak());
            
            var line = lines[index];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCodeBlock = !inCodeBlock;
                continue;
            }

            if (inCodeBlock)
            {
                AddCodeRuns(line);
                continue;
            }

            var heading = Regex.Match(line, "^(#{1,3})\\s+(.*)$");
            var bullet = Regex.Match(line, @"^\s*[-*]\s+(.*)$");
            
            if (heading.Success)
            {
                AddInlineRuns(heading.Groups[2].Value, true, heading.Groups[1].Length == 1 ? 17 : 14);
                continue;
            }
            
            if (bullet.Success)
            {
                AddInlineRuns("• " + bullet.Groups[1].Value, false, 0);
                continue;
            }
            
            AddInlineRuns(line, false, 0);
        }
    }

    private void AddCodeRuns(string text)
    {
        var theme = ThemeManager.UiTheme;
        const string tokenPattern =
            @"//.*|/\*.*?\*/|""(?:\\.|[^""])*""|'(?:\\.|[^'])*'|\b(?:return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof|class|namespace|using|public|private|protected|static|const|new|var|void|int|char|short|long|float|double|bool|true|false|null)\b|\b(?:0x[0-9a-fA-F]+|\d+)\b|\b[A-Za-z_][A-Za-z0-9_]*(?=\s*\()";
        var cursor = 0;
        foreach (Match match in Regex.Matches(text, tokenPattern))
        {
            AddCodeRun(text[cursor..match.Index], theme.Default);
            var token = match.Value;
            var color = token.StartsWith("//", StringComparison.Ordinal) || token.StartsWith("/*", StringComparison.Ordinal)
                ? theme.Comments
                : token.StartsWith('"') || token.StartsWith('\'')
                    ? theme.Strings
                    : Regex.IsMatch(token, @"^(return|if|else|for|while|do|goto|switch|case|default|break|continue|struct|enum|typedef|sizeof|class|namespace|using|public|private|protected|static|const|new)$")
                        ? theme.Keywords
                        : Regex.IsMatch(token, @"^(void|int|char|short|long|float|double|bool|true|false|null)$")
                            ? theme.Types
                            : Regex.IsMatch(token, @"^(0x[0-9a-fA-F]+|\d+)$")
                                ? theme.Numbers
                                : theme.FunctionCalls;
            AddCodeRun(token, color);
            cursor = match.Index + match.Length;
        }

        AddCodeRun(text[cursor..], theme.Default);
    }

    private void AddCodeRun(string text, string color)
    {
        if (text.Length == 0) return;
        Inlines?.Add(new Run(text)
        {
            FontFamily = new FontFamily("avares://RevZ/Assets/Fonts/JetBrainsMono-Regular.ttf#JetBrains Mono"),
            FontSize = 12,
            Foreground = Brush.Parse(color)
        });
    }

    private void AddInlineRuns(string text, bool heading, double size)
    {
        var matches = Regex.Matches(text, @"(\*\*|`)(.+?)(\1)");
        var cursor = 0;
        
        foreach (Match match in matches)
        {
            AddRun(text[cursor..match.Index], heading, size, false);
            var marker = match.Groups[1].Value;
            
            AddRun(match.Groups[2].Value, heading, size, marker == "**", marker == "`");
            cursor = match.Index + match.Length;
        }
        
        AddRun(text[cursor..], heading, size, false);
    }

    private void AddRun(string text, bool heading, double size, bool bold, bool code = false)
    {
        if (text.Length == 0) return;
        var run = new Run(text)
        {
            FontWeight = bold || heading ? FontWeight.Bold : FontWeight.Normal,
            FontSize = size > 0 ? size : 13,
            Foreground = code ? UiBrushes.Get("CodeInline") : Foreground
        };
        Inlines?.Add(run);
    }
}
