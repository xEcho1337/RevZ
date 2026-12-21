using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Views.Overlays;

namespace RevZ.Utils;

public static class DialogUtils
{
    public static Task ShowErrorAsync(string title, string message, Control? owner = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return Dispatcher.UIThread.InvokeAsync<Task>(() => ShowErrorAsync(title, message, owner)).GetTask().Unwrap();

        var window = owner == null
            ? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
            : TopLevel.GetTopLevel(owner);
        var host = window?.GetVisualDescendants().OfType<OverlayHost>().FirstOrDefault();
        if (host != null)
            return host.ShowErrorAsync(title, message);

        Console.Error.WriteLine($"{title}: {message}");
        return Task.CompletedTask;
    }
}
