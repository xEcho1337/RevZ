using Avalonia;
using Avalonia.Controls;
using Revbro.Views;

namespace Revbro.Utils;

public static class DialogUtils
{
    public static async void ShowErrorAsync(string title, string message)
    {
        var dialog = new ErrorDialogWindow(title, message);
        var owner = (Application.Current?.ApplicationLifetime
                     as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;

        if (owner is not null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }
}
