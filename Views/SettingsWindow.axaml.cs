using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RevZ.Core.AI.MCP;
using RevZ.Theme;

namespace RevZ.Views;

public partial class SettingsWindow : Window, INotifyPropertyChanged
{
    public bool IsMac { get; } = OperatingSystem.IsMacOS();

    public string TitleBarText { get; set; } = "RevZ — Settings";

    public IReadOnlyList<ThemeDefinition> AvailableThemes => Themes.All;

    public ThemeDefinition SelectedUiTheme
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            ThemeManager.SetUiTheme(value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedUiTheme)));
        }
    } = ThemeManager.UiTheme;

    public ThemeDefinition SelectedSyntaxTheme
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            ThemeManager.SetSyntaxTheme(value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedSyntaxTheme)));
        }
    } = ThemeManager.SyntaxTheme;

    public new event PropertyChangedEventHandler? PropertyChanged;

    public SettingsWindow()
    {
        InitializeComponent();
        DataContext = this;

        if (!IsMac)
            WindowDecorations = WindowDecorations.BorderOnly;
    }

    private async void AddMcp_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
            return;

        button.IsEnabled = false;
        McpStatus.Text = "Connecting to OpenCode…";
        try
        {
            var endpoint = await McpHttpServer.StartAsync();
            var configured = await new McpClientManager().ConnectRevbroHttpAsync(endpoint);
            McpStatus.Text = configured
                ? "RevZ MCP was added to OpenCode."
                : "OpenCode configuration could not be updated.";
        }
        catch (Exception exception)
        {
            McpStatus.Text = $"MCP setup failed: {exception.Message}";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void MinimizeWindow(object? sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaximizeWindow(object? sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowChrome.CornerRadius = new CornerRadius(10);
            WindowState = WindowState.Normal;
        }
        else
        {
            WindowChrome.CornerRadius = new CornerRadius(0);
            WindowState = WindowState.Maximized;
        }
    }

    private void CloseWindow(object? sender, RoutedEventArgs e)
        => Close();

    private void Header_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsInteractiveHeaderElement(e.Source))
            return;

        if (e.ClickCount == 1)
            BeginMoveDrag(e);
    }

    private static bool IsInteractiveHeaderElement(object? source)
        => source is Visual visual
           && visual.GetSelfAndVisualAncestors().Any(candidate => candidate is Menu or MenuItem or Button);
}
