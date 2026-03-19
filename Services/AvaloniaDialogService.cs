using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Disassembler.Services;

public static class AvaloniaDialogService
{
    public static async Task ShowErrorAsync(string title, string message)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        var dialog = new Avalonia.Controls.Window
        {
            Title = title,
            Width = 360,
            Height = 180,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        dialog.Content = BuildContent(message, dialog.Close);

        if (desktop.MainWindow is not null)
        {
            await dialog.ShowDialog(desktop.MainWindow);
            return;
        }

        dialog.Show();
    }

    private static StackPanel BuildContent(string message, System.Action closeDialog)
    {
        var closeButton = new Button
        {
            Content = "OK",
            Width = 90,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        closeButton.Click += (_, _) => closeDialog();

        return new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap
                },
                closeButton
            }
        };
    }
}
