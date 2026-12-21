using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Utils;
using RevZ.Views;
using RevZ.Views.Overlays;

namespace RevZ.RegressionTests;

internal static class OverlayDialogs
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        test("Error dialogs queue inside their owner and restore the original focus", () =>
        {
            using var shell = new Shell();
            shell.Background.Focus();
            var first = DialogUtils.ShowErrorAsync("First error", "First line\nSecond line", shell.Window);
            var second = DialogUtils.ShowErrorAsync("Second error", "Second message", shell.Window);
            Pump();
            assert(!first.IsCompleted && !second.IsCompleted && !shell.Interface.IsHitTestVisible,
                "Showing an error did not block the underlying interface.");
            var view = shell.Host.GetVisualDescendants().OfType<ErrorDialogView>().Single();
            assert(view.Title == "First error" && view.Message == "First line\nSecond line", "The first error was replaced.");
            var message = view.FindControl<SelectableTextBlock>("MessageText")!;
            message.SelectAll();
            message.Copy();
            Pump();
            assert(shell.Window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == view.Message,
                "Error details cannot be selected and copied.");
            view.FindControl<Button>("OkButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            assert(first.IsCompleted && !second.IsCompleted && shell.Host.HasOverlays, "Closing one error completed the entire queue.");
            assert(shell.Host.GetVisualDescendants().OfType<ErrorDialogView>().Single().Title == "Second error", "The queued error was lost.");
            Press(shell.Window, Key.Escape);
            assert(second.IsCompleted && !shell.Host.HasOverlays && shell.Interface.IsHitTestVisible,
                "Escape did not close the final error.");
            assert(ReferenceEquals(shell.Window.FocusManager!.GetFocusedElement(), shell.Background),
                "Focus did not return to the original input.");
        });

        test("Modal overlays preserve button appearance while blocking background mouse and keyboard input", () =>
        {
            using var shell = new Shell();
            var presenter = shell.BackgroundButton.GetVisualDescendants().OfType<ContentPresenter>().First();
            var background = presenter.Background?.ToString();
            var foreground = presenter.Foreground?.ToString();
            var clicks = 0;
            shell.BackgroundButton.Click += (_, _) => clicks++;
            var input = new TextBox();
            var session = shell.Host.Show(input, new OverlayOptions { DismissOnBackdrop = false });
            shell.Background.Focus();
            assert(!ReferenceEquals(shell.Window.FocusManager!.GetFocusedElement(), shell.Background),
                "Background focus was not blocked immediately when opening the overlay.");
            Pump();
            assert(shell.BackgroundButton.IsEffectivelyEnabled && presenter.Background?.ToString() == background
                && presenter.Foreground?.ToString() == foreground, "Opening an overlay changed the background button style.");
            var location = shell.BackgroundButton.TranslatePoint(new Point(5, 5), shell.Window)!.Value;
            shell.Window.MouseDown(location, MouseButton.Left, RawInputModifiers.None);
            shell.Window.MouseUp(location, MouseButton.Left, RawInputModifiers.None);
            shell.BackgroundButton.Focus();
            Press(shell.Window, Key.Enter);
            shell.Background.Focus();
            shell.Window.KeyTextInput("modal input");
            assert(clicks == 0 && shell.Background.Text == "Original input" && input.Text == "modal input",
                "Background controls received mouse or keyboard input through an overlay.");
            session.Close();
            Pump();
            shell.Window.MouseDown(location, MouseButton.Left, RawInputModifiers.None);
            shell.Window.MouseUp(location, MouseButton.Left, RawInputModifiers.None);
            assert(clicks == 1, "Closing the overlay did not restore background interaction.");
        });

        test("An error above settings traps keyboard focus and preserves the underlying view", () =>
        {
            using var shell = new Shell();
            var input = new TextBox { Text = "Settings value" };
            var settings = shell.Host.Show(input, new OverlayOptions { FocusInitialControl = () => input.Focus() });
            Pump();
            var error = shell.Host.ShowErrorAsync("Invalid theme", "Details");
            Pump();
            input.Focus();
            assert(input.IsEffectivelyEnabled && !ReferenceEquals(shell.Window.FocusManager!.GetFocusedElement(), input),
                "An underlying overlay was disabled or stole focus from the active error.");
            for (var index = 0; index < 5; index++)
            {
                Press(shell.Window, Key.Tab);
                var focused = shell.Window.FocusManager!.GetFocusedElement() as Visual;
                var view = shell.Host.GetVisualDescendants().OfType<ErrorDialogView>().Single();
                assert(focused != null && view.IsVisualAncestorOf(focused), "Tab escaped the active dialog.");
            }
            Press(shell.Window, Key.Escape);
            assert(error.IsCompleted && settings.IsOpen && ReferenceEquals(settings.Content, input) && input.Text == "Settings value",
                "Closing an error disposed or changed the settings view.");
            assert(ReferenceEquals(shell.Window.FocusManager!.GetFocusedElement(), input), "Nested focus was not restored.");
            Press(shell.Window, Key.Escape);
            assert(settings.Completion.IsCompleted && !shell.Host.HasOverlays, "Settings did not close through the common API.");
        });

        test("Progress cannot be dismissed and may finish behind an error", () =>
        {
            using var shell = new Shell();
            shell.Background.Focus();
            var progress = shell.Host.Show(new TextBlock { Text = "Decompiling…" }, new OverlayOptions { CanDismiss = false });
            Pump();
            Press(shell.Window, Key.Escape);
            shell.Window.MouseDown(new Point(2, 2), MouseButton.Left, RawInputModifiers.None);
            shell.Window.MouseUp(new Point(2, 2), MouseButton.Left, RawInputModifiers.None);
            assert(progress.IsOpen, "Escape or a background click dismissed an active operation.");
            var error = shell.Host.ShowErrorAsync("Operation failed", "Details");
            Pump();
            progress.Close();
            assert(!progress.IsOpen && shell.Host.HasOverlays, "Completing progress removed the error.");
            Press(shell.Window, Key.Enter);
            assert(error.IsCompleted && !shell.Host.HasOverlays, "Enter did not acknowledge the error.");
            assert(ReferenceEquals(shell.Window.FocusManager!.GetFocusedElement(), shell.Background),
                "Focus returned to a removed progress overlay.");
        });

        test("Error requests from a worker thread are marshalled and completed on window closure", () =>
        {
            using var shell = new Shell();
            var request = Task.Run(() => DialogUtils.ShowErrorAsync("Worker error", "Details", shell.Window));
            WaitUntil(() => shell.Host.HasOverlays);
            var queued = shell.Host.ShowErrorAsync("Queued error", "Details");
            shell.Window.Close();
            WaitUntil(() => request.IsCompleted);
            assert(queued.IsCompleted && !shell.Host.HasOverlays, "Closing the owner left waiting dialog tasks behind.");
            var late = shell.Host.ShowErrorAsync("Late error", "The background operation finished after closing.");
            assert(late.IsCompleted && !shell.Host.HasOverlays, "A late error reopened a detached overlay host.");
        });

        test("Overlay actions support acceptance, cancellation and backdrop dismissal", () =>
        {
            using var shell = new Shell();
            OverlaySession? patch = null;
            var accepts = 0;
            patch = shell.Host.Show(new TextBox(), new OverlayOptions
            {
                Accept = () => { accepts++; patch!.Close(); }
            });
            Pump();
            Press(shell.Window, Key.Enter);
            assert(accepts == 1 && patch.Completion.IsCompleted, "The overlay did not deliver the accept action.");
            var settings = shell.Host.Show(new Button { Content = "Settings" });
            Pump();
            shell.Window.MouseDown(new Point(2, 2), MouseButton.Left, RawInputModifiers.None);
            shell.Window.MouseUp(new Point(2, 2), MouseButton.Left, RawInputModifiers.None);
            assert(settings.Completion.IsCompleted && !shell.Host.HasOverlays, "The configured backdrop did not dismiss settings.");
        });

        test("Closed overlay content can be shown again and long errors keep their actions visible", () =>
        {
            using var shell = new Shell();
            var input = new TextBox { Text = "Reusable view" };
            var first = shell.Host.Show(input);
            Pump();
            assert(ReferenceEquals(shell.Window.FocusManager!.GetFocusedElement(), input), "The content did not receive initial focus.");
            first.Close();
            var second = shell.Host.Show(input);
            Pump();
            assert(input.Text == "Reusable view" && second.IsOpen, "Reusing a closed overlay lost its state.");
            var error = shell.Host.ShowErrorAsync("Long diagnostic", string.Join('\n', Enumerable.Repeat("Diagnostic details.", 100)));
            Pump();
            var view = shell.Host.GetVisualDescendants().OfType<ErrorDialogView>().Single();
            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().Single();
            var ok = view.FindControl<Button>("OkButton")!;
            var location = ok.TranslatePoint(new Point(), shell.Window)!.Value;
            assert(scroll.Extent.Height > scroll.Viewport.Height && location.Y >= 0
                && location.Y + ok.Bounds.Height <= shell.Window.Bounds.Height, "Long diagnostics pushed the dismiss action off screen.");
            Press(shell.Window, Key.Escape);
            assert(error.IsCompleted && second.IsOpen, "Closing the diagnostic lost the reusable view.");
        });
    }

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Pump();
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private static void WaitUntil(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            Pump();
            if (timer.Elapsed > TimeSpan.FromSeconds(5))
                throw new InvalidOperationException("The overlay did not complete its operation.");
            Thread.Sleep(1);
        }
        Pump();
    }

    private sealed class Shell : IDisposable
    {
        public Window Window { get; }
        public TextBox Background { get; } = new() { Text = "Original input" };
        public Button BackgroundButton { get; } = new() { Content = "Background action", Classes = { "sidebar-action" } };
        public StackPanel Interface { get; } = new();
        public OverlayHost Host { get; } = new();

        public Shell()
        {
            var panel = new Panel();
            Interface.Children.Add(Background);
            Interface.Children.Add(BackgroundButton);
            panel.Children.Add(Interface);
            panel.Children.Add(Host);
            Host.StateChanged += (_, _) => Interface.IsHitTestVisible = !Host.HasOverlays;
            Window = new Window { Width = 700, Height = 600, Content = panel };
            Window.Show();
            Pump();
        }

        public void Dispose() => Window.Close();
    }
}
