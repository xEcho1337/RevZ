using Avalonia;
using Avalonia.Controls;
using Revbro.Views;
using System.Threading.Tasks;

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

    public static async Task<bool> ShowConfirmationAsync(string title, string message)
    {
        var dialog = new ToolConfirmationWindow(title, message);
        var owner = (Application.Current?.ApplicationLifetime
                     as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        return owner is not null && await dialog.ShowDialog<bool>(owner);
    }
}
