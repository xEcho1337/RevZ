using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core.Plugins;
using System.Linq;
using Avalonia.Markup.Xaml;
using Revbro.ViewModels;
using Revbro.Views;

namespace Revbro;

public class App : Application
{
    public App()
    {
        Name = "Revbro";
    }
    
    private void AppAbout_OnClick(object? sender, System.EventArgs args) {

    }

    private void AppSettings_OnClick(object? sender, System.EventArgs args) {
    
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
