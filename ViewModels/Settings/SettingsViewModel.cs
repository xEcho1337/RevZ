using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using RevZ.Config;
using RevZ.Core.AI;
using RevZ.Core.Pets;
using RevZ.Theme;

namespace RevZ.ViewModels.Settings;

public partial class SettingsViewModel : ObservableObject
{
    private static readonly HashSet<string> BuiltInProviderIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "anthropic", "openai", "deepseek", "google", "mistral", "subq"
    };

    public IReadOnlyList<string> AvailableNamings => ["RevZ", "Ghidra", "IDA"];
    public ObservableCollection<AiProviderSettingsViewModel> Providers { get; } = [];

    public bool AiProvidersChanged { get; private set; }

    public event Action<bool>? TextWrappingChanged;
    public event Action<bool>? IsolatedPanelsChanged;
    public event Action<bool>? ShowInstructionBytesChanged;
    public event Action<bool>? PetEnabledChanged;
    public event Action<PetDefinition?>? SelectedPetChanged;
    public IReadOnlyList<PetDefinition> AvailablePets => PetCatalog.All;
    public event Action? FunctionNamingChanged;

    /// <summary>Raised after a theme is imported, so menus can be rebuilt.</summary>
    public event Action? ThemesChanged;

    // Snapshot of the theme list: a new instance after each import makes the
    // card selectors rebuild.
    [ObservableProperty]
    private IReadOnlyList<ThemeDefinition> _availableThemes = Themes.All.ToArray();

    [ObservableProperty]
    private ThemeDefinition _selectedUiTheme = ThemeManager.UiTheme;

    [ObservableProperty]
    private ThemeDefinition _selectedSyntaxTheme = ThemeManager.SyntaxTheme;

    [ObservableProperty]
    private string _selectedNaming = ReadNaming();

    [ObservableProperty]
    private bool _decompilerTextWrapping;

    [ObservableProperty]
    private bool _showInstructionBytes;

    [ObservableProperty]
    private bool _isolatedPanels;

    [ObservableProperty]
    private bool _decompileOnDemand = ConfigManager.CurrentConfig.DecompileOnDemand;

    [ObservableProperty]
    private bool _petEnabled = ConfigManager.CurrentConfig.PetEnabled;

    [ObservableProperty]
    private PetDefinition? _selectedPet = PetCatalog.Find(ConfigManager.CurrentConfig.SelectedPetId);

    [ObservableProperty]
    private bool _isAppearanceSelected = true;

    public bool IsAiSelected => !IsAppearanceSelected;

    // Disassembly + hex text size.
    public string TextSizeLabel => TextSizeManager.Format(TextSizeManager.Scale);
    public bool CanDecreaseTextSize => TextSizeManager.CanDecrease(TextSizeManager.Scale);
    public bool CanIncreaseTextSize => TextSizeManager.CanIncrease(TextSizeManager.Scale);

    // Decompiler text size.
    public string DecompilerTextSizeLabel => TextSizeManager.Format(TextSizeManager.DecompilerScale);
    public bool CanDecreaseDecompilerTextSize => TextSizeManager.CanDecrease(TextSizeManager.DecompilerScale);
    public bool CanIncreaseDecompilerTextSize => TextSizeManager.CanIncrease(TextSizeManager.DecompilerScale);

    public SettingsViewModel()
        : this(ConfigManager.CurrentConfig.DecompilerTextWrapping,
            ConfigManager.CurrentConfig.ShowInstructionBytes,
            ConfigManager.CurrentConfig.IsolatedPanels)
    {
    }

    public SettingsViewModel(bool decompilerTextWrapping, bool showInstructionBytes, bool isolatedPanels)
    {
        DecompilerTextWrapping = decompilerTextWrapping;
        ShowInstructionBytes = showInstructionBytes;
        IsolatedPanels = isolatedPanels;
        LoadProviders();
    }

    public void SelectAppearance()
    {
        if (IsAppearanceSelected)
            return;

        IsAppearanceSelected = true;
        OnPropertyChanged(nameof(IsAiSelected));
    }

    public void SelectAi()
    {
        if (!IsAppearanceSelected)
            return;

        IsAppearanceSelected = false;
        OnPropertyChanged(nameof(IsAiSelected));
    }

    public void DecreaseTextSize() => ChangeTextSize(-TextSizeManager.Step);

    public void IncreaseTextSize() => ChangeTextSize(TextSizeManager.Step);

    public void DecreaseDecompilerTextSize() => ChangeDecompilerTextSize(-TextSizeManager.Step);

    public void IncreaseDecompilerTextSize() => ChangeDecompilerTextSize(TextSizeManager.Step);

    private void ChangeTextSize(double delta)
    {
        TextSizeManager.SetScale(TextSizeManager.Scale + delta);
        OnPropertyChanged(nameof(TextSizeLabel));
        OnPropertyChanged(nameof(CanDecreaseTextSize));
        OnPropertyChanged(nameof(CanIncreaseTextSize));
    }

    private void ChangeDecompilerTextSize(double delta)
    {
        TextSizeManager.SetDecompilerScale(TextSizeManager.DecompilerScale + delta);
        OnPropertyChanged(nameof(DecompilerTextSizeLabel));
        OnPropertyChanged(nameof(CanDecreaseDecompilerTextSize));
        OnPropertyChanged(nameof(CanIncreaseDecompilerTextSize));
    }

    /// <summary>Refreshes the theme list and applies the imported theme to the interface.</summary>
    public void ApplyImportedUiTheme(ThemeDefinition theme)
    {
        RefreshThemes();
        SelectedUiTheme = theme;
    }

    /// <summary>Refreshes the theme list and applies the imported theme to the decompiler.</summary>
    public void ApplyImportedSyntaxTheme(ThemeDefinition theme)
    {
        RefreshThemes();
        SelectedSyntaxTheme = theme;
    }

    private void RefreshThemes()
    {
        AvailableThemes = Themes.All.ToArray();
        ThemesChanged?.Invoke();
    }

    public void AddCompatibleProvider()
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

    public void RemoveProvider(AiProviderSettingsViewModel provider)
    {
        if (!Providers.Remove(provider))
            return;

        SaveAiProviders();
    }

    partial void OnSelectedUiThemeChanged(ThemeDefinition value) => ThemeManager.SetUiTheme(value);

    partial void OnSelectedSyntaxThemeChanged(ThemeDefinition value) => ThemeManager.SetSyntaxTheme(value);

    partial void OnSelectedNamingChanged(string value)
    {
        ConfigManager.CurrentConfig.FunctionNaming = value;
        FunctionNamingChanged?.Invoke();
    }

    partial void OnDecompilerTextWrappingChanged(bool value) => TextWrappingChanged?.Invoke(value);

    partial void OnShowInstructionBytesChanged(bool value) => ShowInstructionBytesChanged?.Invoke(value);

    partial void OnIsolatedPanelsChanged(bool value) => IsolatedPanelsChanged?.Invoke(value);

    partial void OnDecompileOnDemandChanged(bool value)
    {
        ConfigManager.CurrentConfig.DecompileOnDemand = value;
        ConfigManager.Save(ConfigManager.CurrentConfig);
    }

    partial void OnPetEnabledChanged(bool value)
    {
        ConfigManager.CurrentConfig.PetEnabled = value;
        ConfigManager.Save(ConfigManager.CurrentConfig);
        PetEnabledChanged?.Invoke(value);
    }

    partial void OnSelectedPetChanged(PetDefinition? value)
    {
        if (value is null)
            return;

        ConfigManager.CurrentConfig.SelectedPetId = value.Id;
        ConfigManager.Save(ConfigManager.CurrentConfig);
        SelectedPetChanged?.Invoke(value);
    }

    private void LoadProviders()
    {
        var savedProviders = ConfigManager.CurrentConfig.AiProviders ?? [];
        foreach (var definition in AiProviderRegistry.BuiltInDefinitions())
        {
            var saved = savedProviders.FirstOrDefault(provider =>
                string.Equals(provider.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
            Providers.Add(new AiProviderSettingsViewModel(new AiProviderSettings
            {
                Id = definition.Id,
                Name = definition.Name,
                BaseUrl = definition.BaseUrl,
                ApiKey = saved?.ApiKey ?? definition.ApiKey,
                Protocol = definition.Protocol,
                Enabled = saved?.Enabled ?? !string.IsNullOrWhiteSpace(definition.ApiKey)
            }, SaveAiProviders, isCustom: false));
        }

        foreach (var provider in savedProviders.Where(provider =>
                     !BuiltInProviderIds.Contains(provider.Id)
                     && !AiProviderRegistry.IsRemovedProvider(provider.Id)
                     && Enum.IsDefined(provider.Protocol)))
        {
            Providers.Add(new AiProviderSettingsViewModel(provider, SaveAiProviders, isCustom: true));
        }
    }

    private void SaveAiProviders()
    {
        ConfigManager.CurrentConfig.AiProviders = Providers.Select(provider => provider.ToSettings()).ToList();
        ConfigManager.Save(ConfigManager.CurrentConfig);
        AiProvidersChanged = true;
        OnPropertyChanged(nameof(AiProvidersChanged));
    }

    private static string ReadNaming() => ConfigManager.CurrentConfig.FunctionNaming.ToLowerInvariant() switch
    {
        "ghidra" => "Ghidra",
        "ida" => "IDA",
        _ => "RevZ"
    };
}

public sealed partial class AiProviderSettingsViewModel : ObservableObject
{
    private readonly Action _changed;

    public bool IsCustom { get; }
    public bool IsBuiltIn => !IsCustom;
    public bool ShowsEndpoint => IsCustom;

    [ObservableProperty] private string _id;
    [ObservableProperty] private string _name;
    [ObservableProperty] private string _baseUrl;
    [ObservableProperty] private string? _apiKey;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private AiProviderProtocol _protocol;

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

    partial void OnIdChanged(string value) => _changed();
    partial void OnNameChanged(string value) => _changed();
    partial void OnBaseUrlChanged(string value) => _changed();
    partial void OnApiKeyChanged(string? value) => _changed();
    partial void OnEnabledChanged(bool value) => _changed();
    partial void OnProtocolChanged(AiProviderProtocol value) => _changed();

    public AiProviderSettings ToSettings() => new()
    {
        Id = Id.Trim(),
        Name = Name.Trim(),
        BaseUrl = BaseUrl.Trim(),
        ApiKey = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey,
        Protocol = Protocol,
        Enabled = Enabled
    };
}
