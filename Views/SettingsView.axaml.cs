using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using RevZ.Config;
using RevZ.Core.AI;
using RevZ.Theme;

namespace RevZ.Views;

public partial class SettingsView : UserControl, INotifyPropertyChanged
{
    private static readonly HashSet<string> BuiltInProviderIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "anthropic", "openai", "deepseek", "google", "mistral"
    };
    private readonly Action<bool>? _textWrappingChanged;
    private readonly Action<bool>? _isolatedPanelsChanged;
    private readonly Action<bool>? _showInstructionBytesChanged;
    private readonly Action? _functionNamingChanged;

    public IReadOnlyList<ThemeDefinition> AvailableThemes => Themes.All;
    public IReadOnlyList<string> AvailableNamings => ["RevZ", "Ghidra", "IDA"];

    public ObservableCollection<AiProviderSettingsViewModel> Providers { get; } = [];
    public bool AiProvidersChanged { get; private set; }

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

    public bool ShowInstructionBytes
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _showInstructionBytesChanged?.Invoke(value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowInstructionBytes)));
        }
    }

    public bool IsolatedPanels
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _isolatedPanelsChanged?.Invoke(value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsolatedPanels)));
        }
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    public SettingsView()
        : this(false, null)
    {
    }

    public SettingsView(bool decompilerTextWrapping, Action<bool>? textWrappingChanged)
        : this(decompilerTextWrapping, textWrappingChanged, null, null)
    {
    }

    public SettingsView(bool decompilerTextWrapping, Action<bool>? textWrappingChanged,
        Action? functionNamingChanged, Action<bool>? isolatedPanelsChanged = null,
        Action<bool>? showInstructionBytesChanged = null)
    {
        DecompilerTextWrapping = decompilerTextWrapping;
        IsolatedPanels = ConfigManager.CurrentConfig.IsolatedPanels;
        ShowInstructionBytes = ConfigManager.CurrentConfig.ShowInstructionBytes;
        _textWrappingChanged = textWrappingChanged;
        _isolatedPanelsChanged = isolatedPanelsChanged;
        _showInstructionBytesChanged = showInstructionBytesChanged;
        _functionNamingChanged = functionNamingChanged;
        var savedProviders = ConfigManager.CurrentConfig.AiProviders ?? [];
        foreach (var definition in AiProviderRegistry.BuiltInDefinitions())
        {
            var saved = savedProviders.FirstOrDefault(provider =>
                string.Equals(provider.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
            var settings = new AiProviderSettings
            {
                Id = definition.Id,
                Name = definition.Name,
                BaseUrl = definition.BaseUrl,
                ApiKey = saved?.ApiKey ?? definition.ApiKey,
                Protocol = definition.Protocol,
                Enabled = saved?.Enabled ?? !string.IsNullOrWhiteSpace(definition.ApiKey)
            };
            Providers.Add(new AiProviderSettingsViewModel(settings, SaveAiProviders, isCustom: false));
        }

        foreach (var provider in savedProviders.Where(provider => !BuiltInProviderIds.Contains(provider.Id)
                     && !AiProviderRegistry.IsRemovedProvider(provider.Id)
                     && Enum.IsDefined(provider.Protocol)))
            Providers.Add(new AiProviderSettingsViewModel(provider, SaveAiProviders, isCustom: true));
        InitializeComponent();
        DataContext = this;
    }

    public void FocusInitialControl() => NavAppearance.Focus();

    public bool IsAppearanceSelected { get; private set; } = true;
    public bool IsAiSelected => !IsAppearanceSelected;

    private void NavAppearance_OnClick(object? sender, RoutedEventArgs e) => SelectPage(true);
    private void NavAi_OnClick(object? sender, RoutedEventArgs e) => SelectPage(false);

    private void SelectPage(bool appearance)
    {
        if (IsAppearanceSelected == appearance)
            return;
        IsAppearanceSelected = appearance;
        NavAppearance.Classes.Set("selected", appearance);
        NavAi.Classes.Set("selected", !appearance);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAppearanceSelected)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAiSelected)));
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
        AiProvidersChanged = true;
    }
    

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
    public bool ShowsEndpoint => IsCustom;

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
