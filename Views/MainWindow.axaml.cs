using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Core;
using RevZ.Core.AI;
using RevZ.Core.AI.MCP;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf;
using RevZ.Core.Elf.Parser;
using RevZ.Core.Hex;
using RevZ.Core.Patching;
using RevZ.Core.Utils;
using RevZ.Config;
using RevZ.Theme;
using RevZ.Utils;
using RevZ.ViewModels;
using RevZ.ViewModels.Panels.Chat;
using RevZ.ViewModels.Settings;
using RevZ.Views.Overlays;

namespace RevZ.Views;

public record FunctionItem(string Name, ulong Address);

public enum NodeKind
{
    Challenge,

    Section,

    Function
}

public enum ThemeMenuKind
{
    Ui,

    Syntax
}

public sealed class TreeNode : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private object? _payload;

    public required string Name
    {
        get => _name;
        set
        {
            if (_name == value)
                return;

            _name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }
    public required NodeKind Kind { get; init; }

    public string IconPath =>
        Kind switch
        {
            NodeKind.Challenge => "/Assets/Icons/new/code.svg",
            NodeKind.Section => "/Assets/Icons/new/folder.svg",
            NodeKind.Function => "/Assets/Icons/new/braces.svg",
            _ => "/Assets/Icons/new/code.svg"
        };

    public ObservableCollection<TreeNode> Children { get; } = [];
    public object? Payload
    {
        get => _payload;
        set
        {
            if (ReferenceEquals(_payload, value))
                return;

            _payload = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Payload)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private NativeMenu? _uiThemeMenu;
    private NativeMenu? _syntaxThemeMenu;
    private MenuItem? _fallbackUiThemeMenu;
    private MenuItem? _fallbackSyntaxThemeMenu;
    private bool _configurationReady;
    private readonly List<WorkspacePaneView> _workspacePanes = [];
    private WorkspacePaneView? _activeWorkspacePane;
    private IReadOnlyList<DisassemblyEntry>? _disassemblyItems;
    private HexDocument? _hexDocument;
    private SettingsView? _settingsView;
    private SettingsViewModel? _settingsViewModel;
    private OverlaySession? _settingsOverlay;
    private OverlaySession? _progressOverlay;
    private bool _isPatchingInstruction;

    public bool IsSettingsOpen
    {
        get;
        private set
        {
            if (field == value)
                return;

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSettingsOpen)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsModalOpen)));
        }
    }

    public bool IsModalOpen => WindowOverlays?.HasOverlays == true;
    public OverlayHost Overlays => WindowOverlays;

    public ChatToolViewModel ChatViewModel { get; } =
        new(new AiClient(AiConfig.FromEnvironment()));

    public bool IsMac { get; } = OperatingSystem.IsMacOS();
    public bool IsNativeMenuSupported => IsMac;
    public Thickness SidebarHeaderMargin => IsMac ? new(8, 36, 8, 12) : new(8, 8, 8, 12);

    public bool InvertConditionals
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            foreach (var pane in _workspacePanes)
                pane.SetDecompilerOptions(value, TextWrapping);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(InvertConditionals)));
            SaveConfiguration();
        }
    }

    public bool TextWrapping
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            foreach (var pane in _workspacePanes)
                pane.SetDecompilerOptions(InvertConditionals, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TextWrapping)));
            SaveConfiguration();
        }
    }

    public bool ShowInstructionBytes
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            foreach (var pane in _workspacePanes)
                pane.SetShowInstructionBytes(value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowInstructionBytes)));
            SaveConfiguration();
        }
    } = true;

    public bool IsolatedPanels
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            foreach (var pane in _workspacePanes)
                pane.SetIsolatedPanels(value);

            AgentPanel?.Classes.Set("isolated", value);
            ContentGrid?.Classes.Set("isolated", value);
            UpdateAgentPanelClip();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsolatedPanels)));
            SaveConfiguration();
        }
    }

    public ObservableCollection<RecentFile> RecentFiles { get; } = [];
    public bool NoRecentFiles => RecentFiles.Count == 0;
    public bool HasRecentFiles => RecentFiles.Count > 0;

    public bool IsWorkspaceLoading
    {
        get;
        private set
        {
            if (field == value)
                return;

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWorkspaceLoading)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanExportBinary)));
            UpdateProgressOverlay();
        }
    }

    private Decompiler? _decompiler;
    private CancellationTokenSource? _modelDiscovery;

    public bool HasFileLoaded
    {
        get;
        private set
        {
            if (field == value)
                return;

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasFileLoaded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWorkSpaceOpen)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWelcomeOpen)));
        }
    }

    public string TitleBarText
    {
        get;
        set
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleBarText)));
        }
    } = "RevZ";

    public bool IsSidebarOpen
    {
        get;
        set
        {
            if (field == value)
                return;

            if (field && SidebarLayout?.ColumnDefinitions[0].ActualWidth is >= 200 and var width)
                _savedSidebarWidth = width;

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSidebarOpen)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SidebarColWidth)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SidebarMinWidth)));
            FirePanelStateChanged();
        }
    } = true;

    public bool IsAgentOpen
    {
        get;
        set
        {
            if (field == value)
                return;

            if (field)
                _savedAgentWidth = Math.Max(200, ContentGrid?.ColumnDefinitions[1].ActualWidth ?? 250);

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAgentOpen)));
            FirePanelStateChanged();
        }
    } = true;

    public bool AnyPanelOpen => IsSidebarOpen || IsAgentOpen || _workspacePanes.Count > 0;
    public bool IsWorkSpaceOpen => HasFileLoaded;
    public bool IsWelcomeOpen => !HasFileLoaded;

    private double _savedSidebarWidth = 260;
    private IReadOnlyList<TreeNode> _functionTreeRoots = [];
    private double _savedAgentWidth = 350;

    public GridLength SidebarColWidth => new(IsSidebarOpen ? _savedSidebarWidth : 0);
    public double SidebarMinWidth => IsSidebarOpen ? 200 : 0;

    public GridLength AgentColWidth => IsAgentOpen
        ? new GridLength(_savedAgentWidth)
        : new GridLength(0);

    public double AgentPanelMinWidth => IsAgentOpen ? 200 : 0;

    public new event PropertyChangedEventHandler? PropertyChanged;

    private void FirePanelStateChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AnyPanelOpen)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentColWidth)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentPanelMinWidth)));
        SaveConfiguration();
    }

    public MainWindow()
    {
        InitializeComponent();
        WindowOverlays.StateChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsModalOpen)));
        PetOverlay.IsVisible = ConfigManager.CurrentConfig.PetEnabled;
        _workspacePanes.Add(InitialWorkspacePane);
        _activeWorkspacePane = InitialWorkspacePane;
        InitialWorkspacePane.SplitRequested += WorkspacePane_SplitRequested;
        InitialWorkspacePane.CloseRequested += WorkspacePane_CloseRequested;
        InitialWorkspacePane.InstructionPatchRequested += WorkspacePane_InstructionPatchRequested;
        InitialWorkspacePane.SetCanClosePane(false);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, TrackWorkspacePane);
        AddHandler(PointerPressedEvent, TrackWorkspacePane, RoutingStrategies.Tunnel);
        RevZTools.FunctionChanged += OnRevbroFunctionChanged;
        RevZTools.InstructionsPatched += OnRevbroInstructionsPatched;
        RevZTools.FunctionRenamed += OnRevbroFunctionRenamed;
        LoadThemes();
        TextSizeManager.SetScale(ConfigManager.CurrentConfig.TextScale);
        TextSizeManager.SetDecompilerScale(ConfigManager.CurrentConfig.DecompilerTextScale);

        InvertConditionals = ConfigManager.CurrentConfig.EarlyReturnStyle;
        TextWrapping = ConfigManager.CurrentConfig.DecompilerTextWrapping;
        ShowInstructionBytes = ConfigManager.CurrentConfig.ShowInstructionBytes;
        IsSidebarOpen = ConfigManager.CurrentConfig.SidebarOpen;
        IsAgentOpen = ConfigManager.CurrentConfig.AIPanelOpen;
        IsolatedPanels = ConfigManager.CurrentConfig.IsolatedPanels;
        _configurationReady = true;
        ThemeManager.ThemeChanged += SaveConfiguration;
        InitializeThemeMenu();
        InitializeFallbackThemeMenu();

        if (IsMac)
        {
            OpenBinaryMenuItem.InputGesture = new KeyGesture(Key.O, KeyModifiers.Meta);
            ExportCMenuItem.InputGesture = new KeyGesture(Key.E, KeyModifiers.Meta);
            EarlyReturnMenuItem.InputGesture = new KeyGesture(Key.J, KeyModifiers.Meta);
            SettingsMenuItem.InputGesture = new KeyGesture(Key.I, KeyModifiers.Meta);
        }

        // Keep the native resize border on X11 while avoiding a second title bar.

        if (!IsMac)
            WindowDecorations = WindowDecorations.BorderOnly;

        RecentFiles.CollectionChanged += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoRecentFiles)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRecentFiles)));
        };

        DataContext = this;
        LoadRecentFiles();

        if (!Design.IsDesignMode)
            _ = PrintAvailableModelsAsync();

        DragDrop.AddDropHandler(this, OnDrop);
        DragDrop.AddDragOverHandler(this, OnDragOver);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        FitToScreen();
    }

    private void FitToScreen()
    {
        if (WindowState != WindowState.Normal)
            return;

        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;

        if (screen is null)
            return;

        var scale = screen.Scaling;
        var area = screen.WorkingArea;

        var maxW = area.Width / scale * 0.95;
        var maxH = area.Height / scale * 0.95;

        var w = Math.Max(MinWidth, Math.Min(Width, maxW));
        var h = Math.Max(MinHeight, Math.Min(Height, maxH));

        Width = w;
        Height = h;
        Position = new PixelPoint(area.X + (int)((area.Width - w * scale) / 2), area.Y + (int)((area.Height - h * scale) / 2));
    }

    private void OnRevbroFunctionChanged(string functionName)
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var pane in _workspacePanes)
                pane.RefreshFunction(functionName);
        });
    }

    private void OnRevbroFunctionRenamed(string oldName, string newName)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_decompiler is null)
                return;

            foreach (var pane in _workspacePanes)
                pane.RenameFunction(oldName, newName);
            RenameFunctionTreeNode(oldName, newName);
            _disassemblyItems = BuildDisassemblyEntries(_decompiler);
            foreach (var pane in _workspacePanes)
                pane.SetDisassemblyItems(_disassemblyItems);
        });
    }

    private void RenameFunctionTreeNode(string oldName, string newName)
    {
        foreach (var root in _functionTreeRoots)
            RenameFunctionTreeNode(root, oldName, newName);
        ApplySymbolsFilter();
    }

    private static void RenameFunctionTreeNode(TreeNode node, string oldName, string newName)
    {
        if (node.Kind == NodeKind.Function && node.Name == oldName)
        {
            node.Name = newName;

            if (node.Payload is FunctionItem item)
                node.Payload = item with { Name = newName };
        }

        foreach (var child in node.Children)
            RenameFunctionTreeNode(child, oldName, newName);
    }

    private void InitializeThemeMenu()
    {
        _uiThemeMenu = Resources["UiThemeMenu"] as NativeMenu;
        _syntaxThemeMenu = Resources["SyntaxThemeMenu"] as NativeMenu;
        PopulateNativeThemeMenu(_uiThemeMenu, ThemeManager.UiTheme, ThemeMenuKind.Ui);
        PopulateNativeThemeMenu(_syntaxThemeMenu, ThemeManager.SyntaxTheme, ThemeMenuKind.Syntax);
    }

    private void PopulateNativeThemeMenu(NativeMenu? menu, ThemeDefinition selected, ThemeMenuKind kind)
    {
        if (menu is null)
            return;

        menu.Items.Clear();
        foreach (var theme in Themes.All)
        {
            var item = new NativeMenuItem
            {
                Header = theme.Name,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = ReferenceEquals(theme, selected)
            };
            item.Click += (_, _) => SetTheme(theme.Name, kind);
            menu.Items.Add(item);
        }

        var importItem = new NativeMenuItem { Header = "Import theme…" };
        importItem.Click += async (_, _) => await ImportThemeAsync(kind);
        menu.Items.Add(importItem);
    }

    private void InitializeFallbackThemeMenu()
    {
        _fallbackUiThemeMenu = FallbackUiThemeMenu;
        _fallbackSyntaxThemeMenu = FallbackSyntaxThemeMenu;
        PopulateFallbackThemeMenu(_fallbackUiThemeMenu, ThemeManager.UiTheme, ThemeMenuKind.Ui);
        PopulateFallbackThemeMenu(_fallbackSyntaxThemeMenu, ThemeManager.SyntaxTheme, ThemeMenuKind.Syntax);
    }

    private void PopulateFallbackThemeMenu(MenuItem? menu, ThemeDefinition selected, ThemeMenuKind kind)
    {
        if (menu is null)
            return;

        menu.Items.Clear();
        foreach (var theme in Themes.All)
        {
            var item = new MenuItem
            {
                Header = theme.Name,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = ReferenceEquals(theme, selected),
                Tag = kind
            };
            item.Click += FallbackThemeMenuItem_OnClick;
            menu.Items.Add(item);
        }

        var importItem = new MenuItem { Header = "Import theme…" };
        importItem.Click += async (_, _) => await ImportThemeAsync(kind);
        menu.Items.Add(importItem);
    }

    private void LoadThemes()
    {
        var themes = ThemeLoader.LoadAll();

        if (themes.Count == 0)
            themes = [new ThemeDefinition("github-dark", "GitHub Dark")];

        Themes.ReplaceAll(themes);

        var uiTheme = themes.FirstOrDefault(theme => theme.Id == ConfigManager.CurrentConfig.UITheme) ?? themes.First();
        var syntaxTheme = themes.FirstOrDefault(theme => theme.Id == ConfigManager.CurrentConfig.DecompilerTheme) ?? themes.First();
        ThemeManager.Initialize(uiTheme, syntaxTheme);
    }

    private async Task ImportThemeAsync(ThemeMenuKind kind)
    {
        var theme = await ThemeImport.PickAndImportAsync(this);

        if (theme is not null)
        {
            if (kind == ThemeMenuKind.Ui)
                ThemeManager.SetUiTheme(theme);
            else
                ThemeManager.SetSyntaxTheme(theme);
        }

        RefreshThemeMenus();
    }

    private void RefreshThemeMenus()
    {
        InitializeThemeMenu();
        InitializeFallbackThemeMenu();
    }

    private void FallbackThemeMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Header: string themeName })
            return;

        SetTheme(themeName, (sender as MenuItem)?.Tag is ThemeMenuKind kind ? kind : ThemeMenuKind.Ui);
    }

    private void SetTheme(string themeName, ThemeMenuKind kind)
    {
        var theme = Themes.All.FirstOrDefault(candidate => candidate.Name == themeName);

        if (theme is null)
            return;

        if (kind == ThemeMenuKind.Ui)
            ThemeManager.SetUiTheme(theme);
        else
            ThemeManager.SetSyntaxTheme(theme);

        UpdateThemeMenuChecks();
    }

    private void SaveConfiguration()
    {
        if (!_configurationReady)
            return;

        ConfigManager.CurrentConfig.UITheme = ThemeManager.UiTheme.Id;
        ConfigManager.CurrentConfig.DecompilerTheme = ThemeManager.SyntaxTheme.Id;
        ConfigManager.CurrentConfig.AIPanelOpen = IsAgentOpen;
        ConfigManager.CurrentConfig.SidebarOpen = IsSidebarOpen;
        ConfigManager.CurrentConfig.EarlyReturnStyle = InvertConditionals;
        ConfigManager.CurrentConfig.DecompilerTextWrapping = TextWrapping;
        ConfigManager.CurrentConfig.ShowInstructionBytes = ShowInstructionBytes;
        ConfigManager.CurrentConfig.IsolatedPanels = IsolatedPanels;
        ConfigManager.CurrentConfig.TextScale = TextSizeManager.Scale;
        ConfigManager.CurrentConfig.DecompilerTextScale = TextSizeManager.DecompilerScale;
        ConfigManager.CurrentConfig.RecentFiles = RecentFiles.Select(file => file.Path).ToList();
        ConfigManager.Save(ConfigManager.CurrentConfig);
    }

    private void LoadRecentFiles()
    {
        if (ConfigManager.CurrentConfig.RecentFiles is not { } paths)
            return;

        foreach (var path in paths.Distinct().Take(5))
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                RecentFiles.Add(new RecentFile(path));
            }
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoRecentFiles)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRecentFiles)));
    }

    private RecentFile AddOrPromoteRecentFile(string path, ElfParser? parser = null)
    {
        var existing = RecentFiles.FirstOrDefault(file => file.Path == path);

        if (existing is not null)
            RecentFiles.Remove(existing);

        var file = parser != null ? new RecentFile(path, parser) : (existing ?? new RecentFile(path));
        RecentFiles.Insert(0, file);

        while (RecentFiles.Count > 5)
            RecentFiles.RemoveAt(RecentFiles.Count - 1);

        SaveConfiguration();
        return file;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (HasUnexportedPatches && !_allowCloseWithPatches)
        {
            e.Cancel = true;

            if (!_confirmingClose)
                _ = ConfirmCloseWithPatchesAsync();

            return;
        }

        ClosePatchEditor();
        _modelDiscovery?.Cancel();
        WindowOverlays.CloseAll();
        SaveConfiguration();
        ThemeManager.ThemeChanged -= SaveConfiguration;
        RevZTools.FunctionChanged -= OnRevbroFunctionChanged;
        RevZTools.InstructionsPatched -= OnRevbroInstructionsPatched;
        RevZTools.FunctionRenamed -= OnRevbroFunctionRenamed;
        base.OnClosing(e);
    }

    private void UpdateThemeMenuChecks()
    {
        foreach (var item in _uiThemeMenu?.Items.OfType<NativeMenuItem>() ?? [])
            item.IsChecked = item.Header is { } name && name == ThemeManager.UiTheme.Name;
        foreach (var item in _syntaxThemeMenu?.Items.OfType<NativeMenuItem>() ?? [])
            item.IsChecked = item.Header is { } name && name == ThemeManager.SyntaxTheme.Name;
        foreach (var item in _fallbackUiThemeMenu?.Items.OfType<MenuItem>() ?? [])
            item.IsChecked = item.Header is string name && name == ThemeManager.UiTheme.Name;
        foreach (var item in _fallbackSyntaxThemeMenu?.Items.OfType<MenuItem>() ?? [])
            item.IsChecked = item.Header is string name && name == ThemeManager.SyntaxTheme.Name;
    }

    private async Task PrintAvailableModelsAsync()
    {
        _modelDiscovery?.Cancel();
        using var discovery = new CancellationTokenSource();
        _modelDiscovery = discovery;
        try
        {
            var progress = new Progress<IReadOnlyList<string>>(available =>
            {
                if (!ReferenceEquals(_modelDiscovery, discovery) || discovery.IsCancellationRequested)
                    return;
                // A partial catalog must not replace a selection whose provider is still being queried.
                var selected = ChatViewModel.Sessions.Select(session => session.SelectedModel)
                    .OfType<string>().Where(model => !string.IsNullOrWhiteSpace(model));
                ChatViewModel.SetModels(available.Concat(selected));
            });
            var models = await ChatViewModel.ViewModel.Client.FetchModelsAsync(discovery.Token, progress);
            if (!ReferenceEquals(_modelDiscovery, discovery) || discovery.IsCancellationRequested)
                return;
            ChatViewModel.SetModels(models);
            Console.WriteLine("Available AI models:");
            foreach (var model in models)
                Console.WriteLine($"- {model}");
        }
        catch (OperationCanceledException) when (discovery.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Unable to fetch AI models: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_modelDiscovery, discovery))
                _modelDiscovery = null;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles() is not { } files)
            return;

        foreach (var file in files)
        {
            try
            {
                var path = file.Path.AbsolutePath;
                var parser = new ElfParser(path);
                AddOrPromoteRecentFile(path, parser);
            }
            catch (InvalidElfFile)
            {
            }
        }
    }

    private void FileOpen_OnClick(object? sender, EventArgs e)
    {
        if (IsModalOpen || IsWorkspaceLoading || _isExportingBinary)
            return;

        OpenFileAndShow(sender, new RoutedEventArgs());
    }

    private void FallbackFileOpen_OnClick(object? sender, RoutedEventArgs e)
    {
        FileOpen_OnClick(sender, e);
    }

    private void AppSettings_OnClick(object? sender, System.EventArgs args)
        => ShowSettings();

    public void ShowSettings()
    {
        if (IsModalOpen)
            return;

        var settingsViewModel = new SettingsViewModel(TextWrapping, ShowInstructionBytes, IsolatedPanels);
        settingsViewModel.TextWrappingChanged += value => TextWrapping = value;
        settingsViewModel.FunctionNamingChanged += UpdateFunctionNaming;
        settingsViewModel.IsolatedPanelsChanged += value => IsolatedPanels = value;
        settingsViewModel.ShowInstructionBytesChanged += value => ShowInstructionBytes = value;
        settingsViewModel.ThemesChanged += RefreshThemeMenus;
        settingsViewModel.PetEnabledChanged += value => PetOverlay.IsVisible = value;
        settingsViewModel.SelectedPetChanged += PetOverlay.SetPet;
        _settingsViewModel = settingsViewModel;
        _settingsView = new SettingsView(settingsViewModel);
        IsSettingsOpen = true;
        _settingsOverlay = Overlays.Show(_settingsView, new OverlayOptions
        {
            Margin = new Thickness(32),
            MaxWidth = 900,
            MaxHeight = 660,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            FocusInitialControl = _settingsView.FocusInitialControl
        });
        _settingsOverlay.Closed += CloseSettings;
    }

    private async void CloseSettings(object? sender, EventArgs e)
    {
        if (_settingsViewModel is not { } settingsViewModel)
            return;

        _settingsView = null;
        _settingsViewModel = null;
        _settingsOverlay = null;
        IsSettingsOpen = false;
        SaveConfiguration();
        UpdateThemeMenuChecks();

        if (!settingsViewModel.AiProvidersChanged)
            return;

        var config = AiConfig.FromEnvironment();
        foreach (var session in ChatViewModel.Sessions)
            session.UpdateProviderConfiguration(config);
        await PrintAvailableModelsAsync();
    }

    private void UpdateFunctionNaming()
    {
        if (_decompiler is null)
            return;

        foreach (var (oldName, newName) in _decompiler.ApplyFunctionNaming(ConfigManager.CurrentConfig.FunctionNaming))
        {
            foreach (var pane in _workspacePanes)
                pane.RenameFunction(oldName, newName);
            RenameFunctionTreeNode(oldName, newName);
        }

        _disassemblyItems = BuildDisassemblyEntries(_decompiler);
        foreach (var pane in _workspacePanes)
            pane.SetDisassemblyItems(_disassemblyItems);
    }

    private void FallbackAppSettings_OnClick(object? sender, RoutedEventArgs e)
    {
        AppSettings_OnClick(sender, e);
    }

    private async void FileSaveAs_OnClick(object? sender, EventArgs e)
    {
        if (IsModalOpen || _decompiler is not { } decompiler)
            return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export decompiled C",
            SuggestedFileName = Path.GetFileNameWithoutExtension(decompiler.File.Path) + ".c",
            DefaultExtension = "c",
            FileTypeChoices = [new FilePickerFileType("C source") { Patterns = ["*.c"] }]
        });

        if (file == null)
            return;

        try
        {
            var source = await Task.Run(() => string.Join(Environment.NewLine,
                decompiler.DecompileAll().Select(function =>
                    new SourceCodeBuilder
                    {
                        Settings = new SourceCodeBuilderSettings
                        {
                            InvertConditionals = InvertConditionals,
                            StackRenames = decompiler.StackRenames.GetValueOrDefault(function.Symbol.Name)
                        }
                    }.Build(function))));
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await writer.WriteAsync(source);
        }
        catch (Exception exception)
        {
            await DialogUtils.ShowErrorAsync("Export failed", exception.Message, this);
        }
    }

    private void FallbackFileSaveAs_OnClick(object? sender, RoutedEventArgs e)
    {
        FileSaveAs_OnClick(sender, e);
    }

    private void MinimizeWindow(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void ToggleInvertConditionals(object? sender, EventArgs e)
    {
        InvertConditionals = !InvertConditionals;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (IsModalOpen || IsMac || e.KeyModifiers != KeyModifiers.Control)
            return;

        switch (e.Key)
        {
            case Key.O:
                FileOpen_OnClick(sender, e);
                break;
            case Key.S:
                ExportBinary_OnClick(sender, e);
                break;
            case Key.E:
                FileSaveAs_OnClick(sender, e);
                break;
            case Key.I:
                AppSettings_OnClick(sender, e);
                break;
            case Key.J:
                ToggleInvertConditionals(sender, e);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OpenApplicationMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            UpdateThemeMenuChecks();
            menu.Open(button);
        }
    }

    private void FallbackToggleInvertConditionals(object? sender, RoutedEventArgs e)
    {
        ToggleInvertConditionals(sender, e);
    }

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

    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private void Header_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsInteractiveHeaderElement(e.Source))
            return;

        if (e.ClickCount == 1 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private static bool IsInteractiveHeaderElement(object? source)
    {
        return source is Visual visual
            && visual.GetSelfAndVisualAncestors().Any(candidate => candidate is Menu or MenuItem or Button);
    }

    private void ToggleSidebar(object? sender, RoutedEventArgs e)
    {
        IsSidebarOpen = !IsSidebarOpen;
    }

    private void ToggleAgentPanel(object? sender, RoutedEventArgs e)
    {
        IsAgentOpen = !IsAgentOpen;
    }

    private void CloseAgentPanel(object? sender, EventArgs e) => IsAgentOpen = false;

    private void AgentPanelContent_OnSizeChanged(object? sender, SizeChangedEventArgs e)
        => UpdateAgentPanelClip();

    private void UpdateAgentPanelClip()
    {
        if (AgentPanelContent is not { } content)
            return;

        content.Clip = IsolatedPanels
            ? new RectangleGeometry
            {
                Rect = new Rect(content.Bounds.Size),
                RadiusX = Math.Max(0, AgentPanel.CornerRadius.TopLeft - AgentPanel.BorderThickness.Left),
                RadiusY = Math.Max(0, AgentPanel.CornerRadius.TopLeft - AgentPanel.BorderThickness.Top)
            }
            : null;
    }

    private void WorkspacePane_SplitRequested(object? sender, EventArgs e)
    {
        if (sender is not WorkspacePaneView sourcePane)
            return;

        var newPane = new WorkspacePaneView();
        newPane.SetIsolatedPanels(IsolatedPanels);
        newPane.SetShowInstructionBytes(ShowInstructionBytes);
        newPane.SplitRequested += WorkspacePane_SplitRequested;
        newPane.CloseRequested += WorkspacePane_CloseRequested;
        newPane.InstructionPatchRequested += WorkspacePane_InstructionPatchRequested;
        _workspacePanes.Add(newPane);

        if (_decompiler is not null)
        {
            newPane.SetDecompiler(_decompiler, InvertConditionals, TextWrapping);

            if (_hexDocument is not null)
                newPane.SetHexDocument(_hexDocument);

            if (_disassemblyItems is not null)
                newPane.SetDisassemblyItems(_disassemblyItems);
        }

        newPane.SelectViewKind(sourcePane.SelectedView == WorkspaceViewKind.Disassembly
            ? WorkspaceViewKind.Decompiler
            : WorkspaceViewKind.Disassembly);

        RebuildWorkspacePaneLayout();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AnyPanelOpen)));
    }

    private void WorkspacePane_CloseRequested(object? sender, EventArgs e)
    {
        if (sender is not WorkspacePaneView pane || _workspacePanes.Count <= 1)
            return;

        pane.SplitRequested -= WorkspacePane_SplitRequested;
        pane.CloseRequested -= WorkspacePane_CloseRequested;
        pane.InstructionPatchRequested -= WorkspacePane_InstructionPatchRequested;
        _workspacePanes.Remove(pane);
        if (ReferenceEquals(_activeWorkspacePane, pane))
            _activeWorkspacePane = _workspacePanes.FirstOrDefault();
        RebuildWorkspacePaneLayout();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AnyPanelOpen)));
    }

    private void RebuildWorkspacePaneLayout()
    {
        WorkspacePanesGrid.Children.Clear();
        WorkspacePanesGrid.ColumnDefinitions.Clear();

        for (var index = 0; index < _workspacePanes.Count; index++)
        {
            WorkspacePanesGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var pane = _workspacePanes[index];
            pane.SetCanClosePane(_workspacePanes.Count > 1);
            Grid.SetColumn(pane, index * 2);
            WorkspacePanesGrid.Children.Add(pane);

            if (index >= _workspacePanes.Count - 1)
                continue;

            WorkspacePanesGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(5)));
            var splitter = new GridSplitter
            {
                Classes = { "sidebar-section-splitter" },
                Width = 5,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                Background = Brushes.Transparent,
                ResizeDirection = GridResizeDirection.Columns
            };
            Grid.SetColumn(splitter, index * 2 + 1);
            WorkspacePanesGrid.Children.Add(splitter);
        }
    }

    public async void OpenFile()
    {
        var path = await FileUtils.OpenFileAsync();

        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            var parser = new ElfParser(path);
            AddOrPromoteRecentFile(path, parser);
        }
        catch (InvalidElfFile)
        {
            _ = DialogUtils.ShowErrorAsync("Invalid file", "The selected file is not an ELF file.", this);
        }
    }

    public async void OpenFileAndShow(object? sender, RoutedEventArgs e)
    {
        var path = await FileUtils.OpenFileAsync();

        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            var parser = new ElfParser(path);
            var file = new RecentFile(path, parser);

            await LoadWorkspaceAsync(file);
        }
        catch (InvalidElfFile)
        {
            _ = DialogUtils.ShowErrorAsync("Invalid file", "The selected file is not an ELF file.", this);
        }
    }

    public async void ShowRecentFile(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RecentFile file })
        {
            await LoadWorkspaceAsync(file);
        }
    }

    private async Task LoadWorkspaceAsync(RecentFile file)
    {
        if (IsWorkspaceLoading || IsModalOpen)
            return;

        if (!await TryLeaveWorkspaceAsync())
            return;

        var mode = ConfigManager.CurrentConfig.DecompileOnDemand
            ? DecompilationMode.OnDemand : DecompilationMode.All;
        file = AddOrPromoteRecentFile(file.Path, file.HasParser ? file.Parser : null);
        IsWorkspaceLoading = true;
        TitleBarText = $"RevZ — {file.Path}";
        ShowWorkspacePanels();
        HasFileLoaded = true;

        try
        {
            var decompiler = await Task.Run(() =>
            {
                var parser = file.ReloadParser();
                parser.TraversePipeline();

                var result = parser.CreateDecompiler();
                result.Run(mode);

                return result;
            });

            await SetDecompilerAsync(decompiler);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Unable to load workspace: {ex}");
            NotifyPatchState();
            _ = DialogUtils.ShowErrorAsync("Decompilation failed", ex.Message, this);
        }
        finally
        {
            IsWorkspaceLoading = false;
        }
    }

    private void ShowWorkspacePanels()
    {
        IsSidebarOpen = true;
    }

    private void RenameSymbol_OnClick(object? sender, EventArgs e) => RequestRename();

    private void FallbackRenameSymbol_OnClick(object? sender, RoutedEventArgs e) => RequestRename();

    private void TrackWorkspacePane(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Visual source)
        {
            var pane = _workspacePanes.FirstOrDefault(candidate => candidate.IsVisualAncestorOf(source));
            if (pane is not null)
                _activeWorkspacePane = pane;
        }
    }

    private void RequestRename()
    {
        if (IsModalOpen)
            return;

        var focused = FocusManager?.GetFocusedElement() as Visual;
        var pane = focused == null ? _activeWorkspacePane
            : _workspacePanes.FirstOrDefault(candidate => candidate.IsVisualAncestorOf(focused)) ?? _activeWorkspacePane;
        Dispatcher.UIThread.Post(() =>
        {
            if (pane is not null && _workspacePanes.Contains(pane))
                pane.BeginRename();
        }, DispatcherPriority.Background);
    }

    private async Task SetDecompilerAsync(Decompiler decompiler)
    {
        var hexDocument = await HexDocument.LoadAsync(decompiler.File);
        var nodes = new List<TreeNode>();
        _decompiler = decompiler;
        _hexDocument = hexDocument;
        _patchSession = new BinaryPatchSession(decompiler, hexDocument);
        NotifyPatchState();
        RevZTools.SetDecompiler(decompiler, _patchSession);
        foreach (var pane in _workspacePanes)
            pane.SetDecompilerOptions(InvertConditionals, TextWrapping);

        var rootNode = new TreeNode
        {
            Name = Path.GetFileNameWithoutExtension(decompiler.File.Path),
            Kind = NodeKind.Challenge,
        };
        var sections = decompiler.File.Sections;

        var sectionNodes = new List<(TreeNode Node, List<TreeNode> Functions)>();
        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];

            if (section.Header.Size == 0)
                continue;

            var sectionNode = new TreeNode
            {
                Name = section.Name,
                Kind = NodeKind.Section
            };

            var sectionFuncs = decompiler.Asm
                .Select(k => k.Key)
                .Where(k => k.SectionIndex == i)
                .ToList();

            var functionNodes = new List<TreeNode>(sectionFuncs.Count);
            foreach (var function in sectionFuncs)
            {
                functionNodes.Add(new TreeNode
                {
                    Name = function.Name,
                    Kind = NodeKind.Function,
                    Payload = new FunctionItem(function.Name, function.Address)
                });
            }

            if (sectionFuncs.Count > 0)
            {
                rootNode.Children.Add(sectionNode);
                sectionNodes.Add((sectionNode, functionNodes));
            }
        }

        nodes.Add(rootNode);
        _functionTreeRoots = nodes;
        SymbolsFilter.Text = string.Empty;
        ApplySymbolsFilter();

        const int functionBatchSize = 500;
        foreach (var (sectionNode, functionNodes) in sectionNodes)
        {
            for (var offset = 0; offset < functionNodes.Count; offset += functionBatchSize)
            {
                var end = Math.Min(offset + functionBatchSize, functionNodes.Count);
                for (var index = offset; index < end; index++)
                    sectionNode.Children.Add(functionNodes[index]);

                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
        }

        ApplySymbolsFilter();
        var disassemblyItems = await Task.Run(() => BuildDisassemblyEntries(decompiler));
        _disassemblyItems = disassemblyItems;
        foreach (var pane in _workspacePanes)
        {
            await pane.SetDisassemblyItemsIncrementallyAsync(disassemblyItems);
            pane.SetDecompiler(decompiler, InvertConditionals, TextWrapping);
            pane.SetHexDocument(hexDocument);
        }

        var entryFunction = decompiler.File.FindEntryPoint();

        if (entryFunction is not null)
        {
            foreach (var pane in _workspacePanes)
            {
                pane.ShowFunction(entryFunction.Name);
                pane.ShowHexAddress(entryFunction.Address);
            }

            if (FindFunctionNode(nodes, entryFunction.Name) is { } entryNode)
                FunctionsTree.SelectedItem = entryNode;
        }
    }

    private static TreeNode? FindFunctionNode(IEnumerable<TreeNode> nodes, string name)
    {
        foreach (var node in nodes)
        {
            if (node.Kind == NodeKind.Function
                && string.Equals(node.Name, name, StringComparison.Ordinal))
                return node;

            if (FindFunctionNode(node.Children, name) is { } match)
                return match;
        }

        return null;
    }

    private void SymbolsFilter_OnTextChanged(object? sender, TextChangedEventArgs e)
        => ApplySymbolsFilter();

    private void ApplySymbolsFilter()
    {
        if (FunctionsTree == null || SymbolsFilter == null)
            return;

        var query = SymbolsFilter.Text?.Trim();
        FunctionsTree.ItemsSource = string.IsNullOrEmpty(query) ? _functionTreeRoots
            : _functionTreeRoots.Select(node => FilterSymbols(node, query)).OfType<TreeNode>().ToArray();
    }

    private static TreeNode? FilterSymbols(TreeNode node, string query)
    {
        if (node.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            return node;

        var children = node.Children.Select(child => FilterSymbols(child, query)).OfType<TreeNode>().ToArray();

        if (children.Length == 0)
            return null;

        var filtered = new TreeNode
        {
            Name = node.Name,
            Kind = node.Kind,
            Payload = node.Payload
        };
        foreach (var child in children)
            filtered.Children.Add(child);
        return filtered;
    }

    private void FunctionSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_decompiler is null)
            return;

        if (FunctionsTree.SelectedItem is not TreeNode node)
            return;

        if (node.Kind != NodeKind.Function)
            return;

        if (node.Payload is FunctionItem item)
        {
            foreach (var pane in _workspacePanes)
            {
                pane.ShowFunction(item.Name);
                pane.ShowHexAddress(item.Address);
            }
        }
    }

    private static IReadOnlyList<DisassemblyEntry> BuildDisassemblyEntries(Decompiler decompiler)
    {
        var displayList = new List<DisassemblyEntry>();

        var sections = decompiler.File.Sections;

        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];

            if (section.Header.Size == 0)
                continue;

            var isExec = (section.Header.Flags & 0x4) != 0;

            if (isExec)
            {
                displayList.Add(new CommentEntry
                {
                    Address = section.Header.Address - 1,
                    Value = section.Name
                });

                foreach (var (func, instructions) in decompiler.Asm)
                {
                    if (func.SectionIndex != i)
                        continue;

                    displayList.AddRange(
                        instructions.Select(ins => new InstructionEntry
                        {
                            Address = ins.Address,
                            Instruction = ins,
                            Comment = ins.Comment ?? string.Empty
                        })
                    );
                }
            }
            else
            {
                const uint noBits = 8;
                const ulong allocated = 0x2;
                var zeroInitialized = section.Header.Type == noBits && (section.Header.Flags & allocated) != 0;

                if (!zeroInitialized && (section.Header.Address == 0 || section.Data.Length == 0))
                    continue;

                var commentAddress = section.Header.Address > 0
                    ? section.Header.Address - 1
                    : section.Header.Address;

                displayList.Add(new CommentEntry
                {
                    Address = commentAddress,
                    Value = $"{section.Name} (data)"
                });

                displayList.AddRange(BuildDataEntries(section, zeroInitialized));
            }
        }

        foreach (var func in decompiler.File.Functions)
        {
            displayList.Add(new FunctionEntry
            {
                Address = func.Address,
                Name = func.Name
            });
        }

        var sortedList = displayList
            .OrderBy(e => e.Address)
            .ThenBy(e => e is FunctionEntry ? 0 : 1)
            .ToList();

        return sortedList;
    }

    private static IEnumerable<DataEntry> BuildDataEntries(ElfSection section, bool zeroInitialized)
    {
        var data = section.Data;
        var baseAddress = section.Header.Address;
        var length = zeroInitialized ? section.Header.Size : (ulong)data.Length;
        var offset = 0UL;

        while (offset < length)
        {
            if (!zeroInitialized && BinaryUtils.TryReadString(data, (uint)offset, out var text) && text.Length > 0)
            {
                var consumed = text.Length + 1;
                var escaped = TextEscaper.StringLiteral(text);

                yield return new DataEntry
                {
                    Address = baseAddress + offset,
                    Text = $".string \"{escaped}\""
                };

                offset += (ulong)consumed;
                continue;
            }

            var count = (int)Math.Min(16UL, length - offset);
            var bytes = new StringBuilder();

            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                    bytes.Append(", ");

                var value = zeroInitialized ? (byte)0 : data[(int)offset + i];
                bytes.Append($"0x{value:X2}");
            }

            yield return new DataEntry
            {
                Address = baseAddress + offset,
                Text = $".byte {bytes}"
            };

            offset += (ulong)count;
        }
    }
}
