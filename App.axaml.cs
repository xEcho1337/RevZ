using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core.Plugins;
using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using RevZ.Core.AI.MCP;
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
            mainWindow.ShowSettings();
        }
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
            if (!Design.IsDesignMode)
                _ = StartMcpServerAsync(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task StartMcpServerAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            var endpoint = await Task.Run(() => McpHttpServer.StartAsync(() =>
                Dispatcher.UIThread.Post(() => desktop.Shutdown())));
            Console.WriteLine($"RevZ MCP server: {endpoint}");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"RevZ MCP startup failed: {exception.Message}");
        }
    }
}
