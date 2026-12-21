using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using RevZ.Views.Overlays;

namespace RevZ.Views;

public partial class MainWindow
{
    private void UpdateProgressOverlay()
    {
        if (WindowOverlays == null)
            return;

        if (!IsWorkspaceLoading)
        {
            _progressOverlay?.Close();
            _progressOverlay = null;
            return;
        }

        if (_progressOverlay is { IsOpen: true })
            return;

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new ProgressBar { Width = 180, Height = 4, IsIndeterminate = true });
        var label = new TextBlock { Text = "Decompiling…", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 13 };
        label.Bind(TextBlock.ForegroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("TextPrimary"));
        content.Children.Add(label);
        _progressOverlay = Overlays.Show(content, new OverlayOptions
        {
            MaxWidth = 280,
            MaxHeight = 160,
            Padding = new Thickness(24, 18),
            CornerRadius = new CornerRadius(8),
            BackgroundResource = "SurfaceElevated",
            BackdropOpacity = 0,
            CanDismiss = false
        });
    }
}
