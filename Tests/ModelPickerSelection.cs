using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Views.Panels;

namespace RevZ.RegressionTests;

internal static class ModelPickerSelection
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        test("The model picker marks the chosen row and moves its checkmark without closing", () =>
        {
            using var shell = new Shell();
            assert(shell.CheckedModel() == "deepseek/chat", "Opening the picker did not mark the selected model.");
            var scroll = shell.List.GetVisualDescendants().OfType<ScrollViewer>().First();
            var offset = scroll.Offset;
            shell.Click("openai/gpt-5.2");
            assert(shell.Popup.IsOpen && shell.Selection.Value == "openai/gpt-5.2" && shell.CheckedModel() == "openai/gpt-5.2",
                "Choosing a model closed the picker, broke its binding or left the old checkmark.");
            assert(shell.List.SelectedItems!.Count == 1 && scroll.Offset == offset,
                "Choosing a model selected multiple rows or reset the list scroll.");
            var check = shell.List.GetVisualDescendants().OfType<Control>().Single(control =>
                control.Classes.Contains("model-checkmark") && control.IsVisible);
            var point = check.TranslatePoint(default, shell.List)!.Value;
            assert(point.X > shell.List.Bounds.Width - 40 && point.X + check.Bounds.Width <= shell.List.Bounds.Width,
                "The selection checkmark was not aligned to the right of the row.");
            shell.Click("mistral/large");
            assert(shell.Popup.IsOpen && shell.CheckedModel() == "mistral/large" && shell.Selection.Value == "mistral/large",
                "A second selection did not move the checkmark in the open picker.");
        });

        test("Filtering models preserves selection and choosing a filtered result keeps the query", () =>
        {
            using var shell = new Shell();
            var search = shell.Selector.FindControl<TextBox>("SearchBox")!;
            search.Text = "mistral";
            Pump();
            assert(shell.Selection.Value == "deepseek/chat" && shell.CheckedModel() == null,
                "Filtering selected another model or showed a checkmark on an unselected result.");
            shell.Click("mistral/large");
            assert(shell.Popup.IsOpen && search.Text == "mistral" && shell.CheckedModel() == "mistral/large",
                "Choosing a filtered result closed the picker, cleared the query or lost its checkmark.");
            search.Text = "";
            Pump();
            assert(shell.CheckedModel() == "mistral/large", "Clearing the filter did not restore the selected row's checkmark.");
        });

        test("External model changes and catalog refreshes keep the open picker synchronized", () =>
        {
            using var shell = new Shell();
            shell.Selection.Value = "OPENAI/gpt-5.2";
            Pump();
            assert(shell.CheckedModel() == "openai/gpt-5.2", "An external model change did not move the checkmark.");
            shell.Models.Clear();
            shell.Models.Add("openai/gpt-5.2");
            shell.Models.Add("mistral/new-model");
            Pump();
            assert(shell.Popup.IsOpen && shell.CheckedModel() == "openai/gpt-5.2" && shell.Selection.Value == "OPENAI/gpt-5.2",
                "Refreshing model discovery closed the picker or changed its selection.");
            shell.Close();
            shell.Open();
            assert(shell.CheckedModel() == "openai/gpt-5.2", "Reopening lost the selected model's checkmark.");
        });
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private sealed class Shell : IDisposable
    {
        public Window Window { get; }
        public ModelSelector Selector { get; }
        public ObservableCollection<string> Models { get; } = ["deepseek/chat", "openai/gpt-5.2", "mistral/large"];
        public Selection Selection { get; } = new();
        public ListBox List => Selector.FindControl<ListBox>("ModelList")!;
        public Popup Popup => Selector.FindControl<Popup>("ModelPopup")!;

        public Shell()
        {
            Selector = new ModelSelector
            {
                Width = 300,
                ItemsSource = Models
            };
            Selector.Bind(OptionSelector.SelectedItemProperty,
                new Binding(nameof(Selection.Value))
                {
                    Source = Selection,
                    Mode = BindingMode.TwoWay
                });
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

        public void Close()
        {
            Popup.IsOpen = false;
            Pump();
        }

        public void Click(string value)
        {
            var row = List.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => item.DataContext is ModelOption option && option.Value == value);
            var surface = TopLevel.GetTopLevel(row)!;
            var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), surface)!.Value;
            surface.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            surface.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Pump();
        }

        public string? CheckedModel()
        {
            var checks = List.GetVisualDescendants().OfType<Control>().Where(control =>
                control.Classes.Contains("model-checkmark") && control.IsVisible).ToArray();

            if (checks.Length > 1)
                throw new InvalidOperationException("More than one model has a checkmark.");

            return (checks.SingleOrDefault()?.DataContext as ModelOption)?.Value;
        }

        public void Dispose() => Window.Close();
    }

    private sealed class Selection : INotifyPropertyChanged
    {
        public string Value
        {
            get;
            set
            {
                field = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
            }
        } = "deepseek/chat";
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
