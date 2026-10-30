using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Core.AI.MCP;
using RevZ.Theme;

namespace RevZ.Views;

public partial class SettingsWindow : Window, INotifyPropertyChanged
{
    private readonly Action<bool>? _textWrappingChanged;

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

    public bool DecompilerTextWrapping
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _textWrappingChanged?.Invoke(value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DecompilerTextWrapping)));
        }
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    public SettingsWindow()
        : this(false, null)
    {
    }

    public SettingsWindow(bool decompilerTextWrapping, Action<bool>? textWrappingChanged)
    {
        DecompilerTextWrapping = decompilerTextWrapping;
        _textWrappingChanged = textWrappingChanged;
        InitializeComponent();
        DataContext = this;
        ConfigureWindow();
        
        Opened += (_, _) => Dispatcher.UIThread.Post(() => ContentScroll.Offset = default, DispatcherPriority.Loaded);
    }
    
    private void ConfigureWindow()
    {
        if (IsMac)
        {
            WindowDecorations = WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 32;
        }
        else if (OperatingSystem.IsWindows())
        {
            WindowDecorations = WindowDecorations.BorderOnly;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 0;
        }
        else
        {
            WindowDecorations = WindowDecorations.BorderOnly;
            ExtendClientAreaToDecorationsHint = false;
        }
    }

    private void NavAppearance_OnClick(object? sender, RoutedEventArgs e) => ScrollToSection(AppearanceSection, NavAppearance);
    private void NavAi_OnClick(object? sender, RoutedEventArgs e) => ScrollToSection(AiSection, NavAi);

    private void ScrollToSection(Control section, Button navButton)
    {
        var position = section.TranslatePoint(new Point(0, 0), ContentGrid);
        if (position is null) return;

        var maxOffset = Math.Max(0, ContentScroll.Extent.Height - ContentScroll.Viewport.Height);
        var target = Math.Clamp(position.Value.Y, 0, maxOffset);

        ContentScroll.Offset = new Vector(ContentScroll.Offset.X, target);
        SetSelectedNav(navButton);
    }

    private void ContentScroll_OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        var scrollable = ContentScroll.Extent.Height - ContentScroll.Viewport.Height;
        if (scrollable <= 1) return; 

        var aiTop = AiSection.TranslatePoint(new Point(0, 0), ContentScroll)?.Y ?? double.MaxValue;
        var atBottom = ContentScroll.Offset.Y >= scrollable - 1;

        SetSelectedNav(aiTop <= ContentScroll.Viewport.Height / 3 || atBottom
            ? NavAi
            : NavAppearance);
    }

    private void SetSelectedNav(Button selected)
    {
        NavAppearance.Classes.Set("Selected", selected == NavAppearance);
        NavAi.Classes.Set("Selected", selected == NavAi);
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
