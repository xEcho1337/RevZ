using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Rename;
using RevZ.Theme;
using RevZ.Views.Controls;

namespace RevZ.RegressionTests;

internal static class CodeEditing
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        test("Code documents map mixed line endings and the final empty line", () =>
        {
            var document = new CodeDocument("a\r\nb\rc\n");
            assert(document.LineCount == 4 && Enumerable.Range(1, 4).Select(document.GetLineOffset)
                .SequenceEqual(new[] { 0, 3, 5, 7 }), "Line offsets do not preserve CRLF, CR and LF.");
            assert(document.GetLineNumber(2) == 1 && document.GetLineNumber(3) == 2
                && document.GetLineNumber(7) == 4, "Line boundaries map to the wrong source line.");
            document.Text = "";
            assert(document.LineCount == 1 && document.GetLineOffset(1) == 0, "Empty documents lost their first line.");
        });

        test("Code selection copies multiple lines and source remains read-only", () =>
        {
            using var shell = new Shell("int32_t value = 7;\nreturn value;\n");
            shell.Editor.Focus();
            var hotkeys = Application.Current!.PlatformSettings!.HotkeyConfiguration;
            Shortcut(shell.Window, hotkeys.SelectAll[0]);
            Shortcut(shell.Window, hotkeys.Copy[0]);
            assert(shell.Window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == shell.Editor.Text,
                "Copy omitted lines or included UI text.");
            var source = shell.Editor.Text;
            shell.Window.KeyTextInput("overwrite");
            Press(shell.Window, Key.Back);
            Press(shell.Window, Key.Delete);
            Shortcut(shell.Window, hotkeys.Cut[0]);
            shell.Window.Clipboard.SetTextAsync("replacement").GetAwaiter().GetResult();
            Shortcut(shell.Window, hotkeys.Paste[0]);
            assert(shell.Editor.Text == source, "A read-only code view accepted an edit.");
        });

        test("Code pointer selection spans lines and the gutter selects whole source lines", () =>
        {
            using var shell = new Shell("first line\nsecond line\nthird line\n");
            var presenter = shell.Editor.Presenter!;
            var first = presenter.TranslatePoint(new Point(1, 8), shell.Window)!.Value;
            var last = presenter.TranslatePoint(new Point(60, shell.Editor.LineHeight + 8), shell.Window)!.Value;
            shell.Window.MouseDown(first, MouseButton.Left, RawInputModifiers.None);
            shell.Window.MouseMove(last, RawInputModifiers.LeftMouseButton);
            shell.Window.MouseUp(last, MouseButton.Left, RawInputModifiers.None);
            assert(shell.Editor.SelectedText.Contains('\n'), "Dragging did not select across source lines.");
            var gutter = shell.Editor.GetVisualDescendants().OfType<CodeGutter>().Single();
            var location = gutter.TranslatePoint(new Point(5, shell.Editor.LineHeight + 8), shell.Window)!.Value;
            shell.Window.MouseDown(location, MouseButton.Left, RawInputModifiers.None);
            shell.Window.MouseUp(location, MouseButton.Left, RawInputModifiers.None);
            assert(shell.Editor.SelectedText == "second line\n", "The gutter did not select the complete logical line.");
        });

        test("Code tabs and shared documents stay synchronized without leaking the previous document", () =>
        {
            using var shell = new Shell("first");
            var original = shell.Editor.Document;
            var next = new CodeDocument("second");
            shell.Editor.Document = next;
            original.Text = "old update";
            assert(shell.Editor.Text == "second", "An inactive document replaced the active source.");
            next.Text = "current update";
            assert(shell.Editor.Text == "current update", "The active document did not update its view.");
            shell.Editor.Text = "programmatic refresh";
            assert(next.Text == "programmatic refresh", "A programmatic source refresh lost document synchronization.");
        });

        test("Code page navigation moves by the viewport and Shift extends the selection", () =>
        {
            using var shell = new Shell(string.Join('\n', Enumerable.Repeat("int value = 7;", 80)));
            shell.Editor.Focus();
            shell.Editor.Select(4, 0);
            Press(shell.Window, Key.PageDown, RawInputModifiers.Shift);
            assert(shell.Editor.Document.GetLineNumber(shell.Editor.CaretOffset) > 5
                && shell.Editor.SelectionStart == 4 && shell.Editor.SelectedText.Contains('\n'),
                "Shift+PageDown did not select a page of source text.");
            Press(shell.Window, Key.PageUp);
            assert(shell.Editor.Document.GetLineNumber(shell.Editor.CaretOffset) == 1
                && shell.Editor.SelectionLength == 0, "PageUp did not return to the first source line.");
        });

        test("Inline rename mirrors occurrences before and after the active occurrence and cancels atomically", () =>
        {
            const string source = "int32_t value = 1;\nvalue = value + 1;\nreturn value;";
            using var shell = new Shell(source);
            var target = CIdentifierScanner.Resolve(source, source.IndexOf("value = value", StringComparison.Ordinal))!;
            var session = new InlineRenameSession(shell.Editor, target);
            shell.Editor.Focus();
            shell.Window.KeyTextInput("result");
            assert(shell.Editor.Text == source.Replace("value", "result")
                && shell.Editor.CaretOffset == session.PrimaryEnd, "A rename lost an occurrence or moved its caret.");
            session.ApplySuggestion("longer_name");
            assert(shell.Editor.Text == source.Replace("value", "longer_name") && session.PrimaryStart > target.Primary.Offset,
                "Changing the name length did not track the primary occurrence.");
            session.Cancel();
            assert(shell.Editor.Text == source && shell.Editor.IsReadOnly && shell.Editor.Highlights.Count == 0,
                "Cancelling a rename left edits or editable source behind.");
        });

        test("Inline rename rejects source changes and collisions while allowing identifier paste and deletion", () =>
        {
            const string source = "int value = 1; int taken = value; return value;";
            using var shell = new Shell(source);
            var target = CIdentifierScanner.Resolve(source, source.IndexOf("value", StringComparison.Ordinal))!;
            var session = new InlineRenameSession(shell.Editor, target);
            shell.Editor.Focus();
            shell.Window.KeyTextInput("bad name;");
            assert(shell.Editor.Text == source, "Typing source syntax changed an identifier.");
            shell.Window.Clipboard!.SetTextAsync("pasted_name").GetAwaiter().GetResult();
            Shortcut(shell.Window, Application.Current!.PlatformSettings!.HotkeyConfiguration.Paste[0]);
            PumpUntil(() => session.CurrentName == "pasted_name");
            Press(shell.Window, Key.Back);
            assert(session.CurrentName == "pasted_nam", "Backspace did not edit the active identifier.");
            session.ApplySuggestion("taken");
            assert(!session.TryCommit() && !session.IsValid, "A colliding rename was accepted.");
            session.ApplySuggestion("renamed");
            assert(session.TryCommit() && shell.Editor.Text == source.Replace("value", "renamed") && shell.Editor.IsReadOnly,
                "A valid rename did not finish in a read-only view.");
        });

        test("External refreshes and document switches do not resurrect stale rename source", () =>
        {
            const string source = "int value = 1; return value;";
            using var shell = new Shell(source);
            var target = CIdentifierScanner.Resolve(source, source.IndexOf("value", StringComparison.Ordinal))!;
            var session = new InlineRenameSession(shell.Editor, target);
            session.ApplySuggestion("temporary");
            RenameResult? result = null;
            session.Finished += finished => result = finished;
            shell.Editor.Document.Text = "x";
            session.Cancel();
            assert(shell.Editor.Text == "x" && shell.Editor.IsReadOnly && result is { Committed: false },
                "Cancelling a stale session overwrote an external source update.");
            shell.Editor.Text = source;
            session = new InlineRenameSession(shell.Editor, target);
            session.ApplySuggestion("temporary");
            var original = shell.Editor.Document;
            shell.Editor.Document = new CodeDocument("// another function");
            assert(original.Text == source && shell.Editor.Text == "// another function" && shell.Editor.IsReadOnly,
                "Switching documents retained a partial rename or modified another function.");
        });

        test("Code wrapping, scrolling and font scaling keep logical line numbers and caret positions aligned", () =>
        {
            using var shell = new Shell(string.Join('\n', Enumerable.Repeat("int value = another_value + a_very_long_identifier;", 80)));
            var lines = shell.Editor.Document.LineCount;
            shell.Editor.WordWrap = true;
            shell.Window.Width = 260;
            Pump();
            assert(shell.Editor.Presenter!.TextLayout.TextLines.Count > lines && shell.Editor.Document.LineCount == lines,
                "Wrapped continuations became source lines or failed to wrap.");
            shell.Editor.FontSize = 20;
            Pump();
            assert(Math.Abs(shell.Editor.Presenter.TextLayout.TextLines[0].Height - shell.Editor.LineHeight) < 0.1,
                "Font scaling left the old line height.");
            shell.Editor.ScrollToVerticalOffset(300);
            Pump();
            assert(shell.Editor.ScrollOffset.Y >= 299, "The code view did not scroll.");
            shell.Editor.WordWrap = false;
            Pump();
            shell.Editor.ScrollToHorizontalOffset(100);
            Pump();
            assert(shell.Editor.ScrollOffset.X > 0, "Unwrapped source lost horizontal scrolling.");
        });

        test("Syntax theme changes invalidate an attached or reattached code presenter", () =>
        {
            using var shell = new Shell("return 42;");
            var original = ThemeManager.SyntaxTheme;
            var other = new ThemeDefinition("code-editor-check", "Code editor check");
            other.Syntax.Keywords = "#123456";
            var before = shell.Editor.Presenter!.TextLayout;
            try
            {
                ThemeManager.SetSyntaxTheme(other);
                Pump();
                assert(!ReferenceEquals(before, shell.Editor.Presenter.TextLayout), "The attached presenter retained the previous syntax theme.");
                shell.Window.Content = null;
                shell.Window.Content = shell.Editor;
                before = shell.Editor.Presenter.TextLayout;
                ThemeManager.SetSyntaxTheme(original);
                Pump();
                assert(!ReferenceEquals(before, shell.Editor.Presenter.TextLayout), "A reattached code presenter lost theme updates.");
            }
            finally
            {
                ThemeManager.SetSyntaxTheme(original);
            }
        });
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Pump();
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private static void Shortcut(Window window, KeyGesture gesture)
    {
        var modifiers = RawInputModifiers.None;
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers |= RawInputModifiers.Control;
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers |= RawInputModifiers.Meta;
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers |= RawInputModifiers.Alt;
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers |= RawInputModifiers.Shift;
        Press(window, gesture.Key, modifiers);
    }

    private static void PumpUntil(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            Pump();
            if (timer.Elapsed > TimeSpan.FromSeconds(5))
                throw new InvalidOperationException("The code editor did not complete its operation.");
            Thread.Sleep(1);
        }
    }

    private sealed class Shell : IDisposable
    {
        public CodeEditor Editor { get; }
        public Window Window { get; }

        public Shell(string text)
        {
            Editor = new CodeEditor { Text = text, FontSize = 16, Padding = new Thickness(20, 0, 0, 0) };
            Editor.Bind(TextBox.FontFamilyProperty, Application.Current!.GetResourceObservable("CodeFont"));
            Window = new Window { Width = 600, Height = 300, Content = Editor };
            Window.Show();
            Pump();
        }

        public void Dispose() => Window.Close();
    }
}
