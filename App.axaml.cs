using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core.Plugins;
using System.Linq;
using Avalonia.Markup.Xaml;
using RevZ.ViewModels;
using RevZ.Views;

namespace RevZ;

public class App : Application
{
    public App()
    {
        Name = "RevZ";
    }
    
    private void AppAbout_OnClick(object? sender, System.EventArgs args) {

    }

    private void AppSettings_OnClick(object? sender, System.EventArgs args)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
            {
                MainWindow: MainWindow mainWindow
            })
        {
            new SettingsWindow(mainWindow.TextWrapping, value => mainWindow.TextWrapping = value).Show();
            return;
        }

        new SettingsWindow().Show();
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
