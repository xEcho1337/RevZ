using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Views.Panels;

namespace RevZ.RegressionTests;

internal static class ReasoningSlider
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        test("Reasoning slider follows the pointer continuously and commits the nearest tick on release", () =>
        {
            using var shell = new Shell();
            var changes = 0;
            shell.Selector.PropertyChanged += (_, change) =>
            {
                if (change.Property == ModelSelector.SelectedReasoningEffortProperty)
                    changes++;
            };
            shell.Down(0);
            foreach (var value in new[] { 0.3, 0.8, 1.3, 1.6, 1.7 })
            {
                shell.Move(value);
                assert(Math.Abs(shell.Slider.Value - value) < 0.02, "Dragging snapped the value instead of following the pointer.");
                var thumb = shell.Track.Thumb!;
                var center = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), shell.Surface)!.Value;
                assert(Math.Abs(center.X - shell.Point(value).X) < 1, "The thumb did not follow the pointer position.");
                assert(shell.Selector.SelectedReasoningEffort == "default", "A drag committed an effort before release.");
            }
            assert(shell.Label.Text == "Medium", "The drag did not preview the nearest reasoning level.");
            shell.Up(1.7);
            assert(shell.Slider.Value == 2 && shell.Selector.SelectedReasoningEffort == "medium" && changes == 1,
                "Releasing did not commit exactly the nearest tick.");
        });

        test("Reasoning track clicks and drags use continuous positions before snapping", () =>
        {
            using var shell = new Shell();
            shell.Down(2.2);
            assert(Math.Abs(shell.Slider.Value - 2.2) < 0.02, "Clicking the upper track did not move to the pointer.");
            shell.Move(2.7);
            assert(Math.Abs(shell.Slider.Value - 2.7) < 0.02 && shell.Selector.SelectedReasoningEffort == "default",
                "Dragging from the track snapped or committed too early.");
            shell.Up(2.7);
            assert(shell.Slider.Value == 3 && shell.Selector.SelectedReasoningEffort == "high", "The upper track did not snap on release.");
            shell.Down(0.7);
            shell.Up(0.7);
            assert(shell.Slider.Value == 1 && shell.Selector.SelectedReasoningEffort == "low", "The lower track did not snap on release.");
        });

        test("Reasoning slider rounds both ways and clamps drags to the available range", () =>
        {
            using var shell = new Shell();
            shell.Down(0);
            shell.Move(1.49);
            shell.Up(1.49);
            assert(shell.Slider.Value == 1, "A value below the midpoint rounded up.");
            shell.Down(1);
            shell.Move(1.51);
            shell.Up(1.51);
            assert(shell.Slider.Value == 2, "A value above the midpoint rounded down.");
            shell.Down(2);
            shell.Move(5);
            shell.Up(5);
            assert(shell.Slider.Value == 4 && shell.Selector.SelectedReasoningEffort == "xhigh", "Dragging past the track exceeded the last effort.");
        });

        test("Clicking the reasoning track animates from the visible thumb to the nearest tick", () =>
        {
            using var shell = new Shell();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            shell.Down(2.2);
            assert(Math.Abs(shell.Slider.Value - 2.2) < 0.02 && shell.Track.Value < 2.1,
                "A track press teleported the thumb to the pointer.");
            shell.Up(2.2);
            assert(shell.Slider.Value == 2 && shell.Track.Value < 2,
                "A track click teleported the thumb to its nearest tick.");
            AnimateUntil(() => shell.Track.Value > 0.01 && shell.Track.Value < 1.99);
            AnimateUntil(() => shell.Track.Value == 2);
            assert(shell.Selector.SelectedReasoningEffort == "medium", "A track animation changed the chosen effort.");
            shell.Down(0.7);
            shell.Up(0.7);
            assert(shell.Slider.Value == 1 && shell.Track.Value > 1, "A backwards track click did not animate.");
            AnimateUntil(() => shell.Track.Value == 1);
        });

        test("Reasoning keyboard steps and external selection changes remain discrete", () =>
        {
            using var shell = new Shell();
            shell.Slider.Focus();
            shell.Key(Key.Right);
            assert(shell.Slider.Value == 1 && shell.Selector.SelectedReasoningEffort == "low", "Arrow keys did not commit a whole reasoning step.");
            shell.Key(Key.End);
            assert(shell.Slider.Value == 4 && shell.Label.Text == "Extra high", "End did not select the last reasoning level.");
            shell.Key(Key.Home);
            assert(shell.Slider.Value == 0 && shell.Selector.SelectedReasoningEffort == "default", "Home did not select Default.");
            shell.Selector.SelectedReasoningEffort = "high";
            assert(shell.Slider.Value == 3 && shell.Label.Text == "High", "An external reasoning selection did not update the slider.");
        });

        test("Releasing reasoning effort animates the thumb and fill without changing the committed effort again", () =>
        {
            using var shell = new Shell();
            var changes = 0;
            shell.Selector.PropertyChanged += (_, change) =>
            {
                if (change.Property == ModelSelector.SelectedReasoningEffortProperty)
                    changes++;
            };
            shell.Down(0);
            shell.Move(1.6);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            shell.Up(1.6);
            assert(shell.Slider.Value == 2 && shell.Track.Value < 2 && shell.Track.Value >= 1.59,
                "The visual thumb teleported to the committed tick on release.");
            AnimateUntil(() => shell.Track.Value > 1.61 && shell.Track.Value < 1.999);
            AnimateUntil(() => shell.Track.Value == 2);
            assert(shell.Selector.SelectedReasoningEffort == "medium" && changes == 1,
                "Animation frames changed the committed reasoning effort.");
        });

        test("A settling reasoning thumb can be grabbed without a jump and external changes cancel settling", () =>
        {
            using var shell = new Shell();
            shell.Down(0);
            shell.Move(1.6);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            shell.Up(1.6);
            var visible = shell.Track.Value;
            shell.Down(visible);
            Pump();
            assert(Math.Abs(shell.Track.Value - visible) < 0.02 && Math.Abs(shell.Slider.Value - visible) < 0.02,
                "Grabbing the settling thumb jumped to its previous target.");
            shell.Move(2.6);
            shell.Up(2.6);
            assert(shell.Slider.Value == 3 && shell.Selector.SelectedReasoningEffort == "high", "An interrupted drag committed an old target.");
            shell.Selector.SelectedReasoningEffort = "low";
            Pump();
            assert(shell.Slider.Value == 1 && shell.Track.Value == 1, "A stale snap animation overrode an external selection.");
        });

        test("Closing the model popup finishes a reasoning drag and reopening does not leave hover dragging", () =>
        {
            using var shell = new Shell();
            shell.Down(1.7);
            shell.Popup.IsOpen = false;
            Pump();
            assert(shell.Slider.Value == 2 && shell.Selector.SelectedReasoningEffort == "medium", "Closing the popup retained a fractional reasoning level.");
            shell.Open();
            shell.Surface.MouseMove(shell.Point(3.2), RawInputModifiers.None);
            Pump();
            assert(shell.Slider.Value == 2 && shell.Selector.SelectedReasoningEffort == "medium", "Reopening left the slider dragging on hover.");
        });

        test("Reasoning capabilities always update the slider, including changes during effort synchronization", () =>
        {
            using var shell = new Shell();
            var panel = shell.Selector.FindControl<Border>("ReasoningEffortPanel")!;
            shell.Selector.PropertyChanged += (_, change) =>
            {
                if (change.Property == ModelSelector.SelectedReasoningEffortProperty)
                    shell.Selector.ReasoningEffortOptions = Array.Empty<string>();
            };
            shell.Down(0);
            shell.Move(1.7);
            shell.Up(1.7);
            assert(panel.IsVisible && !shell.Slider.IsEnabled && shell.Label.Text == "Disabled",
                "A capability update was dropped while synchronizing the selected effort.");
            shell.Selector.ReasoningEffortOptions = new[] { "default", "high" };
            Pump();
            assert(panel.IsVisible && shell.Slider.IsEnabled && shell.Slider.Maximum == 1,
                "Supported reasoning was not re-enabled after an unsupported model.");
            shell.Selector.ReasoningEffortOptions = Array.Empty<string>();
            Pump();
            assert(panel.IsVisible && !shell.Slider.IsEnabled && shell.Label.Text == "Disabled",
                "An unsupported model retained the previous model's reasoning controls.");
        });

        test("Unsupported reasoning stays visible and ignores pointer and keyboard input", () =>
        {
            using var shell = new Shell();
            shell.Selector.SelectedReasoningEffort = "high";
            shell.Selector.ReasoningEffortOptions = Array.Empty<string>();
            Pump();
            var panel = shell.Selector.FindControl<Border>("ReasoningEffortPanel")!;
            assert(panel.IsVisible && !shell.Slider.IsEnabled && shell.Label.Text == "Disabled",
                "Unsupported reasoning hid the bar or left it enabled.");
            shell.Down(0.7);
            shell.Move(1);
            shell.Up(1);
            shell.Key(Key.End);
            assert(shell.Slider.Value == 0 && shell.Label.Text == "Disabled", "A disabled reasoning slider accepted input.");
            shell.Selector.SelectedReasoningEffort = "default";
            shell.Selector.ReasoningEffortOptions = new[] { "default", "high" };
            Pump();
            assert(panel.IsVisible && shell.Slider.IsEnabled && shell.Label.Text == "Default",
                "Supported reasoning did not restore the interactive slider.");
        });
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private static void AnimateUntil(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Pump();

            if (timer.Elapsed > TimeSpan.FromSeconds(2))
                throw new InvalidOperationException("The reasoning slider animation did not reach its expected position.");

            Thread.Sleep(1);
        }
    }

    private sealed class Shell : IDisposable
    {
        public Window Window { get; }
        public ModelSelector Selector { get; } = new()
        {
            Width = 300,
            ItemsSource = new[] { "openai/gpt-5.2" },
            SelectedItem = "openai/gpt-5.2",
            ReasoningEffortOptions = new[] { "default", "low", "medium", "high", "xhigh" }
        };
        public Slider Slider => Selector.FindControl<Slider>("ReasoningEffortSlider")!;
        public Popup Popup => Selector.FindControl<Popup>("ModelPopup")!;
        public TextBlock Label => Selector.FindControl<TextBlock>("ReasoningEffortLabel")!;
        public Track Track => Slider.GetVisualDescendants().OfType<Track>().Single();
        public TopLevel Surface => TopLevel.GetTopLevel(Slider)!;

        public Shell()
        {
            Window = new Window
            {
                Width = 500,
                Height = 400,
                Content = Selector
            };
            Window.Show();
            Open();
        }

        public void Open()
        {
            Selector.FindControl<Button>("SelectorButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }

        public Point Point(double value)
        {
            var halfThumb = Track.Thumb!.Bounds.Width / 2;
            var x = halfThumb + value / Slider.Maximum * (Track.Bounds.Width - 2 * halfThumb);
            return Track.TranslatePoint(new Point(x, Track.Bounds.Height / 2), Surface)!.Value;
        }

        public void Down(double value) => Surface.MouseDown(Point(value), MouseButton.Left, RawInputModifiers.None);

        public void Move(double value)
        {
            Surface.MouseMove(Point(value), RawInputModifiers.LeftMouseButton);
            Pump();
        }

        public void Up(double value)
        {
            Surface.MouseUp(Point(value), MouseButton.Left, RawInputModifiers.None);
            Pump();
        }

        public void Key(Key key)
        {
            Surface.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            Surface.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Pump();
        }

        public void Dispose() => Window.Close();
    }
}
