using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Config;
using RevZ.Core.AI;
using RevZ.Core.AI.MCP;
using RevZ.Theme;

namespace RevZ.Views;

public partial class SettingsWindow : Window, INotifyPropertyChanged
{
    private static readonly HashSet<string> BuiltInProviderIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "opencode", "anthropic", "openai", "deepseek", "google", "mistral"
    };
    private readonly Action<bool>? _textWrappingChanged;
    private readonly Action? _functionNamingChanged;

    public bool IsMac { get; } = OperatingSystem.IsMacOS();

    public string TitleBarText { get; set; } = "RevZ — Settings";

    public IReadOnlyList<ThemeDefinition> AvailableThemes => Themes.All;
    public IReadOnlyList<string> AvailableNamings => ["RevZ", "Ghidra", "IDA"];

    public ObservableCollection<AiProviderSettingsViewModel> Providers { get; } = [];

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

    public string SelectedNaming
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            ConfigManager.CurrentConfig.FunctionNaming = value;
            _functionNamingChanged?.Invoke();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedNaming)));
        }
    } = ConfigManager.CurrentConfig.FunctionNaming.ToLowerInvariant() switch
    {
        "ghidra" => "Ghidra",
        "ida" => "IDA",
        _ => "RevZ"
    };
    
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
        : this(decompilerTextWrapping, textWrappingChanged, null)
    {
    }

    public SettingsWindow(bool decompilerTextWrapping, Action<bool>? textWrappingChanged,
        Action? functionNamingChanged)
    {
        DecompilerTextWrapping = decompilerTextWrapping;
        _textWrappingChanged = textWrappingChanged;
        _functionNamingChanged = functionNamingChanged;
        var savedProviders = ConfigManager.CurrentConfig.AiProviders ?? [];
        foreach (var definition in AiProviderRegistry.BuiltInDefinitions())
        {
            var saved = savedProviders.FirstOrDefault(provider =>
                string.Equals(provider.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
            var settings = new AiProviderSettings
            {
                Id = definition.Id,
                // Built-in labels and endpoints stay fixed, except OpenCode's
                // endpoint which can point to a local or custom service.
                Name = definition.Name,
                BaseUrl = definition.Protocol == AiProviderProtocol.OpenCode
                    && !string.IsNullOrWhiteSpace(saved?.BaseUrl)
                    ? saved.BaseUrl
                    : definition.BaseUrl,
                ApiKey = saved?.ApiKey ?? definition.ApiKey,
                Protocol = definition.Protocol,
                // OpenCode and environment-configured providers are enabled by
                // default; other built-ins remain visible until the user enables them.
                Enabled = saved?.Enabled ?? (definition.Protocol == AiProviderProtocol.OpenCode
                          || !string.IsNullOrWhiteSpace(definition.ApiKey))
            };
            Providers.Add(new AiProviderSettingsViewModel(settings, SaveAiProviders, isCustom: false));
        }

        foreach (var provider in savedProviders.Where(provider => !BuiltInProviderIds.Contains(provider.Id)))
            Providers.Add(new AiProviderSettingsViewModel(provider, SaveAiProviders, isCustom: true));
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
        NavAppearance.Classes.Set("selected", selected == NavAppearance);
        NavAi.Classes.Set("selected", selected == NavAi);
    }

    private void AddCompatible_OnClick(object? sender, RoutedEventArgs e)
    {
        var index = 1;
        string id;
        do id = $"custom-{index++}";
        while (Providers.Any(provider => string.Equals(provider.Id, id, StringComparison.OrdinalIgnoreCase)));

        Providers.Add(new AiProviderSettingsViewModel(new AiProviderSettings
        {
            Id = id,
            Name = "OpenAI-compatible provider",
            BaseUrl = "https://api.openai.com/v1",
            Protocol = AiProviderProtocol.OpenAiCompatible,
            Enabled = false
        }, SaveAiProviders));
        SaveAiProviders();
    }

    private void RemoveProvider_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiProviderSettingsViewModel provider })
        {
            Providers.Remove(provider);
            SaveAiProviders();
        }
    }

    private void SaveAiProviders()
    {
        ConfigManager.CurrentConfig.AiProviders = Providers.Select(provider => provider.ToSettings()).ToList();
        ConfigManager.Save(ConfigManager.CurrentConfig);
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

public sealed class AiProviderSettingsViewModel : INotifyPropertyChanged
{
    private readonly Action _changed;
    public bool IsCustom { get; }
    private string _id;
    private string _name;
    private string _baseUrl;
    private string? _apiKey;
    private bool _enabled;
    private AiProviderProtocol _protocol;

    public AiProviderSettingsViewModel(AiProviderSettings settings, Action changed, bool isCustom = true)
    {
        _changed = changed;
        IsCustom = isCustom;
        _id = settings.Id;
        _name = settings.Name;
        _baseUrl = settings.BaseUrl;
        _apiKey = settings.ApiKey;
        _enabled = settings.Enabled;
        _protocol = settings.Protocol;
    }

    public string Id { get => _id; set => Set(ref _id, value); }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string BaseUrl { get => _baseUrl; set => Set(ref _baseUrl, value); }
    public string? ApiKey { get => _apiKey; set => Set(ref _apiKey, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public AiProviderProtocol Protocol { get => _protocol; set => Set(ref _protocol, value); }
    public bool IsOpenCode => !IsCustom
        && string.Equals(Id, "opencode", StringComparison.OrdinalIgnoreCase);
    public bool ShowsEndpoint => IsCustom || IsOpenCode;

    public AiProviderSettings ToSettings() => new()
    {
        Id = Id.Trim(),
        Name = Name.Trim(),
        BaseUrl = BaseUrl.Trim(),
        ApiKey = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey,
        Protocol = Protocol,
        Enabled = Enabled
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T target, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(target, value)) return;
        target = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        _changed();
    }
}
