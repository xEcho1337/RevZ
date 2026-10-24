using Avalonia.Controls;
using Avalonia.Interactivity;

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
            mainWindow.OpenFile();
    }

    private void ShowRecentFile(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
            mainWindow.ShowRecentFile(sender, e);
    }
}
