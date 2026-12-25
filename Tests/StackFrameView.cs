using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Core.Analysis;
using RevZ.ViewModels;
using RevZ.ViewModels.Panels.Stack;
using RevZ.Views.Panels;

namespace RevZ.RegressionTests;

internal static class StackFrameView
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        test("The stack panel renders compact non-interactive regions and clears stale content", () =>
        {
            var frame = new StackAnalyzer().AnalyzeFrame(StackFrames.InputFunction());
            var model = new StackViewModel();
            var view = new StackView { DataContext = model };
            var window = new Window
            {
                Content = view,
                Width = 620,
                Height = 880
            };
            window.Show();

            try
            {
                model.Layout = frame;
                Dispatcher.UIThread.RunJobs();
                var list = view.GetVisualDescendants().OfType<ItemsControl>().Single();
                var rows = list.Items.Cast<StackFrameRow>().ToArray();
                assert(rows.Any(row => row.IsBuffer && row.Size == "≈ 56 bytes"),
                    "The rendered buffer did not show its estimated extent.");
                assert(rows.Any(row => row.IsCanary && row.Address == "RBP − 0x8"),
                    "The stack offset disappeared with the register markers.");
                var text = view.GetVisualDescendants().OfType<TextBlock>().ToArray();
                assert(text.Any(label => label.Text == "64 bytes") && text.Any(label => label.Text == "72 bytes"),
                    "The summary did not update through its view model bindings.");
                assert(!list.IsHitTestVisible && rows.All(row => row.Height <= 76),
                    "The stack regions remained interactive or retained the expanded detail-row height.");
                using (var capture = window.CaptureRenderedFrame()!)
                    capture.Save("/private/tmp/revz-stack-view-preview.png");

                model.Layout = frame with
                {
                    FunctionName = "empty",
                    FunctionAddress = 0x402000,
                    AllocatedBytes = 0,
                    StackPointerOffset = 0,
                    Regions = []
                };
                Dispatcher.UIThread.RunJobs();
                assert(model.HasLayout && !model.HasRegions && list.Items.Count == 0 && !list.IsEffectivelyVisible
                    && model.FunctionName == "empty" && model.FunctionAddress == "0x402000"
                    && text.Any(label => label.Text == "0 bytes"),
                    "Changing the frame left stale rows or summary values in the bound view.");

                model.ShowStatus("Select a function");
                Dispatcher.UIThread.RunJobs();
                assert(model.Layout is null && !model.HasLayout && list.Items.Count == 0 && !list.IsEffectivelyVisible
                    && text.Any(label => label.Text == "Select a function" && label.IsEffectivelyVisible),
                    "Switching away from a function retained stale stack regions or status text.");
                var state = new WorkspacePaneViewModel();
                state.SelectView(WorkspaceViewKind.Stack);
                assert(state.IsFunctionViewSelected, "The stack viewer hides the function tabs used to choose its function.");
            }
            finally
            {
                window.Close();
            }
        });
    }
}
