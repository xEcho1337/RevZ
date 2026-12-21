using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Views.Panels;

namespace RevZ.RegressionTests;

internal static class MarkdownRendering
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        foreach (var marker in new[] { "---", "-----", "  ---  ", "- - -" })
        {
            test($"Markdown renders {marker} as a horizontal separator", () =>
            {
                var renderer = new MarkdownBlock { Text = $"Before\n{marker}\nAfter" };
                WithWindow(renderer, () =>
                {
                    var rule = renderer.GetVisualDescendants().OfType<Border>()
                        .SingleOrDefault(border => border.Classes.Contains("markdown-rule"));
                    assert(rule is { Height: 1, Background: not null } && rule.Bounds.Width > 0,
                        "The separator was not rendered as a visible line.");
                    assert(renderer.GetVisualDescendants().OfType<SelectableTextBlock>().Select(PlainText)
                        .SequenceEqual(new[] { "Before", "After" }), "The hyphens leaked into prose.");
                });
            });
        }

        test("Horizontal separator detection preserves code, tables, and ordinary hyphens", () =>
        {
            var renderer = new MarkdownBlock
            {
                Text = "```text\n---\n```\n| Value |\n| --- |\n| cell |\nfoo---bar\n--"
            };
            WithWindow(renderer, () =>
            {
                assert(!renderer.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("markdown-rule")),
                    "Hyphens in code or a table became horizontal separators.");
                assert(renderer.GetVisualDescendants().OfType<SelectableTextBlock>().Select(PlainText)
                    .SequenceEqual(new[] { "---", "Value", "cell", "foo---bar", "--" }),
                    "Separator detection changed the surrounding content.");
            });
        });

        test("Fenced code is one selectable multiline region with a language header", () =>
        {
            const string code = "int main() {\n    return 42;\n}";
            var renderer = new MarkdownBlock { Text = $"Before\n```c\n{code}\n```\nAfter", TextWrapping = TextWrapping.Wrap };
            WithWindow(renderer, () =>
            {
                var blocks = renderer.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
                var codeBlock = blocks.SingleOrDefault(block => PlainText(block) == code);
                assert(codeBlock != null, "Each code line was rendered as a separate selection region.");
                var window = (Window)TopLevel.GetTopLevel(codeBlock!)!;
                var first = codeBlock!.TextLayout.HitTestTextPosition(0);
                var last = codeBlock.TextLayout.HitTestTextPosition(code.Length - 1);
                var start = codeBlock.TranslatePoint(new Point(first.X, first.Center.Y), window)!.Value;
                var end = codeBlock.TranslatePoint(new Point(last.Right, last.Center.Y), window)!.Value;
                window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
                assert(codeBlock.SelectedText == code, "Dragging across the block could not select multiple lines.");
                codeBlock.SelectionStart = 0;
                codeBlock.SelectionEnd = code.Length;
                assert(codeBlock.SelectedText == code, "Selecting code lost newlines or indentation.");
                assert(renderer.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "c"),
                    "The fence language was discarded.");
                var frame = codeBlock.GetVisualAncestors().OfType<Border>().FirstOrDefault(border => border.CornerRadius.TopLeft > 0);
                assert(frame is { BorderThickness.Left: > 0, Background: not null, BorderBrush: not null },
                    "The code block has no distinct rounded frame.");
                assert(blocks.Any(block => PlainText(block) == "Before") && blocks.Any(block => PlainText(block) == "After"),
                    "Prose next to the code was lost.");
            });
        });

        foreach (var marker in new[] { "`", "``" })
        {
            test($"Inline code inside bold retains both formats ({marker.Length} backticks)", () =>
            {
                var renderer = new MarkdownBlock { Text = $"Before **use {marker}printf(buf){marker} here** after" };
                WithWindow(renderer, () =>
                {
                    var block = renderer.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                    assert(PlainText(block) == "Before use printf(buf) here after", "Markdown delimiters leaked into the text.");
                    var code = block.Inlines!.OfType<Run>().SingleOrDefault(run => run.Text == "printf(buf)");
                    assert(code is { FontWeight: var weight } && weight == FontWeight.Bold
                        && code.FontFamily.Name.Contains("JetBrains Mono", StringComparison.Ordinal),
                        "Nested inline code lost its monospace font or bold weight.");
                });
            });
        }

        test("Markdown bold uses the bundled bold face rather than a simulated regular face", () =>
        {
            var renderer = new MarkdownBlock { Text = "Regular **important text** regular" };
            WithWindow(renderer, () =>
            {
                var block = renderer.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                var bold = block.Inlines!.OfType<Run>().Single(run => run.Text == "important text");
                var glyph = new Typeface(bold.FontFamily, weight: bold.FontWeight).GlyphTypeface;
                assert(glyph.Weight == FontWeight.Bold && !glyph.FontSimulations.HasFlag(FontSimulations.Bold),
                    "Bold still uses a synthetic weight on the Regular font file.");
            });
        });

        test("Code headers copy only their own full code and omit controls on unlabeled fences", () =>
        {
            const string firstCode = "int main() {\n    return 42;\n}";
            const string secondCode = "mov eax, 60\nsyscall";
            var renderer = new MarkdownBlock
            {
                Text = $"Before\n```c\n{firstCode}\n```\nBetween\n```asm\n{secondCode}\n```\n```\nno header\n```\nAfter"
            };
            WithWindow(renderer, () =>
            {
                var buttons = renderer.GetVisualDescendants().OfType<Button>().ToArray();
                assert(buttons.Length == 2, "Only labeled code blocks should have a header copy button.");
                var window = (Window)TopLevel.GetTopLevel(renderer)!;
                var clipboard = window.Clipboard!;
                var expected = new[] { firstCode, secondCode };
                for (var index = 0; index < buttons.Length; index++)
                {
                    clipboard.SetTextAsync("untouched").GetAwaiter().GetResult();
                    var button = buttons[index];
                    var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                    window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                    var timeout = Stopwatch.StartNew();
                    while (!button.Classes.Contains("copied") && timeout.Elapsed < TimeSpan.FromSeconds(2))
                    {
                        Dispatcher.UIThread.RunJobs();
                        Thread.Sleep(1);
                    }
                    assert(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected[index],
                        "Copy included the fence, header, prose, or another block.");
                    assert(button.Classes.Contains("copied"), "The copy button showed no success feedback.");
                }
            });
        });

        test("Streaming and unlabeled fences preserve their complete code", () =>
        {
            var renderer = new MarkdownBlock { Text = "```python\nfirst()\n\nsecond()" };
            WithWindow(renderer, () =>
            {
                var block = renderer.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                assert(PlainText(block) == "first()\n\nsecond()", "An unclosed streaming fence lost code.");
                renderer.Text = "```\none\ntwo\n```\nprose\n```asm\nret\n```";
                renderer.UpdateLayout();
                var blocks = renderer.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
                assert(blocks.Select(PlainText).SequenceEqual(new[] { "one\ntwo", "prose", "ret" }),
                    "Adjacent fences shared content or swallowed prose: " + string.Join(" | ", blocks.Select(PlainText)));
            });
        });

        foreach (var (markdown, expected) in new[]
        {
            ("**Use ``a ` b`` here**", "Use a ` b here"),
            ("**Use `**literal**` here**", "Use **literal** here"),
            ("`**literal**` and **bold**", "**literal** and bold"),
            ("**unfinished `code", "**unfinished `code")
        })
        {
            test($"Inline code keeps literal markers in {markdown}", () =>
            {
                var renderer = new MarkdownBlock { Text = markdown };
                WithWindow(renderer, () => assert(PlainText(renderer.GetVisualDescendants().OfType<SelectableTextBlock>().Single()) == expected,
                    "Literal markers were interpreted as Markdown."));
            });
        }

        test("A longer fence can contain shorter fences and code that resembles a table", () =>
        {
            const string code = "```c\n| left | right |\n| --- | --- |\n```";
            var renderer = new MarkdownBlock { Text = $"````markdown\n{code}\n````" };
            WithWindow(renderer, () =>
            {
                assert(PlainText(renderer.GetVisualDescendants().OfType<SelectableTextBlock>().Single()) == code,
                    "Nested fences or table-like code escaped the code block.");
            });
        });

        test("Long code lines scroll inside a narrow chat column", () =>
        {
            var renderer = new MarkdownBlock { Text = "```text\n" + new string('x', 500) + "\n```" };
            var message = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
            message.Children.Add(new Border { Padding = new Thickness(10), Child = renderer });
            var chat = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = message
            };
            WithWindow(chat, () =>
            {
                var scroller = renderer.GetVisualDescendants().OfType<ScrollViewer>().Single();
                assert(renderer.Bounds.Width <= chat.Bounds.Width && scroller.Bounds.Width <= renderer.Bounds.Width
                    && scroller.Extent.Width > scroller.Viewport.Width,
                    "A long line expanded the code block instead of scrolling inside it.");
                assert(renderer.GetVisualDescendants().OfType<SelectableTextBlock>().Single().TextLayout.TextLines.Count == 1,
                    "The renderer changed the line breaks inside code.");
            });
        });

        test("Inline code inside bold is formatted in a table cell", () =>
        {
            var renderer = new MarkdownBlock { Text = "| Value |\n| --- |\n| **Use `printf`** |" };
            WithWindow(renderer, () =>
            {
                var cell = renderer.GetVisualDescendants().OfType<SelectableTextBlock>().Single(block => PlainText(block) == "Use printf");
                var code = cell.Inlines!.OfType<Run>().Single(run => run.Text == "printf");
                assert(code.FontWeight == FontWeight.Bold && code.FontFamily.Name.Contains("JetBrains Mono", StringComparison.Ordinal),
                    "Table cells discarded nested inline formatting.");
            });
        });
    }

    private static string PlainText(SelectableTextBlock block)
        => string.Concat(block.Inlines!.OfType<Run>().Select(run => run.Text));

    private static void WithWindow(Control control, Action action)
    {
        var window = new Window { Content = control, Width = 600, Height = 400 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            action();
        }
        finally
        {
            window.Close();
        }
    }
}
