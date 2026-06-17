using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Revbro.Core.Utils;

namespace Revbro.Views;

public partial class WelcomeView : UserControl
{
    public WelcomeView()
    {
        InitializeComponent();
    }

    private void OpenFile(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
            mainWindow.OpenFile(sender, e);
    }

    private void ShowRecentFile(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
            mainWindow.ShowRecentFile(sender, e);
    }
}
