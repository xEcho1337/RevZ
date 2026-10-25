using System;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Revbro.Views.Panels;

public sealed class MarkdownBlock : TextBlock
{
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextBlock.TextProperty)
            Render(change.NewValue as string ?? string.Empty);
    }

    private void Render(string markdown)
    {
        Inlines.Clear();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0) Inlines.Add(new LineBreak());
            var line = lines[index];
            var heading = Regex.Match(line, "^(#{1,3})\\s+(.*)$");
            var bullet = Regex.Match(line, "^\\s*[-*]\\s+(.*)$");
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
            Foreground = code ? new SolidColorBrush(Color.Parse("#93C5FD")) : Foreground
        };
        Inlines.Add(run);
    }
}
