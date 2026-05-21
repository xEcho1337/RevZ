using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Revbro.ViewModels;
using System.Windows.Input;
using Revbro.Theme;

namespace Revbro.Views;

public partial class ReversingWindow : Window
{
    private ReversingViewModel? _viewModel;

    private NativeMenuItem? _oceanItem;
    private NativeMenuItem? _githubItem;
    private NativeMenuItem? _helloItem;

    public ReversingWindow()
    {
        InitializeComponent();

        // Hide in-window menu on macOS (use native menu bar instead)
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var appMenu = this.FindControl<Menu>("AppMenu");
            if (appMenu != null)
                appMenu.IsVisible = false;
        }

        DataContextChanged += OnDataContextChanged;
    }
    
    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        _viewModel = DataContext as ReversingViewModel;

        if (_viewModel == null) return;

        // Build a small native menu with Themes so bindings work at runtime
        var root = new NativeMenu();

        var file = new NativeMenuItem("File");
        var fileSub = new NativeMenu();
        file.Menu = fileSub;
        root.Add(file);

        var edit = new NativeMenuItem("Edit");
        edit.Menu = new NativeMenu();
        root.Add(edit);

        var view = new NativeMenuItem("View");
        var viewSub = new NativeMenu();

        var themes = new NativeMenuItem("Themes");
        var themesSub = new NativeMenu();

        _oceanItem = new NativeMenuItem("Ocean") { IsEnabled = true, IsChecked = _viewModel.IsOceanTheme };
        _oceanItem.Command = new SimpleCommand(() => { _viewModel.IsOceanTheme = true; });

        _githubItem = new NativeMenuItem("Github Dark") { IsEnabled = true, IsChecked = _viewModel.IsGithubDarkTheme };
        _githubItem.Command = new SimpleCommand(() => { _viewModel.IsGithubDarkTheme = true; });

        _helloItem = new NativeMenuItem("Hello Kitty") { IsEnabled = true, IsChecked = _viewModel.IsHelloKittyTheme };
        _helloItem.Command = new SimpleCommand(() => { _viewModel.IsHelloKittyTheme = true; });

        themesSub.Add(_oceanItem);
        themesSub.Add(_githubItem);
        themesSub.Add(_helloItem);

        themes.Menu = themesSub;
        viewSub.Add(themes);

        var graphItem = new NativeMenuItem("Graph Mode") { IsEnabled = true };
        graphItem.Command = new SimpleCommand(() => { _viewModel.IsGraphMode = !_viewModel.IsGraphMode; });
        viewSub.Add(graphItem);

        var resetLayout = new NativeMenuItem("Reset Layout") { IsEnabled = true };
        resetLayout.Command = new SimpleCommand(() => { _viewModel.ResetLayoutCommand(); });
        viewSub.Add(new NativeMenuItemSeparator());
        viewSub.Add(resetLayout);

        view.Menu = viewSub;
        root.Add(view);

        var help = new NativeMenuItem("Help");
        help.Menu = new NativeMenu();
        root.Add(help);

        // Attach the runtime-built native menu to the window (no XAML-native menu present)
        NativeMenu.SetMenu(this, root);

        // Subscribe to Theme changes to update checked state
        ThemeManager.ThemeChanged -= OnThemeChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;

        // Populate in-window AppMenu Themes submenu so it updates live
        try
        {
            var appMenu = this.FindControl<Menu>("AppMenu");
            var themesPlaceholder = appMenu?.FindControl<MenuItem>("ThemesSubMenuPlaceholder");
            
            if (themesPlaceholder == null) return;
            
            // Ensure Items collection
            themesPlaceholder.Items.Clear();

            var ocean = new MenuItem { Header = "_Ocean", Command = _viewModel.SetOceanThemeCommand };
            ocean.Bind(MenuItem.IsCheckedProperty, new Avalonia.Data.Binding(nameof(ReversingViewModel.IsOceanTheme))
            {
                Source = _viewModel, 
                Mode = Avalonia.Data.BindingMode.TwoWay
            });

            var github = new MenuItem { Header = "_Github Dark", Command = _viewModel.SetGithubDarkThemeCommand };
            github.Bind(MenuItem.IsCheckedProperty, new Avalonia.Data.Binding(nameof(ReversingViewModel.IsGithubDarkTheme))
            {
                Source = _viewModel, 
                Mode = Avalonia.Data.BindingMode.TwoWay
            });

            var hello = new MenuItem { Header = "_Hello Kitty", Command = _viewModel.SetHelloKittyThemeCommand };
            hello.Bind(MenuItem.IsCheckedProperty, new Avalonia.Data.Binding(nameof(ReversingViewModel.IsHelloKittyTheme))
            {
                Source = _viewModel, 
                Mode = Avalonia.Data.BindingMode.TwoWay
            });

            themesPlaceholder.Items.Add(ocean);
            themesPlaceholder.Items.Add(github);
            themesPlaceholder.Items.Add(hello);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ReversingWindow] Failed to populate in-window Themes submenu: {ex}");
        }
    }

    private void Header_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnThemeChanged()
    {
        var cur = ThemeManager.Current;
        if (_oceanItem != null) _oceanItem.IsChecked = ReferenceEquals(cur, Themes.Ocean);
        if (_githubItem != null) _githubItem.IsChecked = ReferenceEquals(cur, Themes.GitHubDark);
        if (_helloItem != null) _helloItem.IsChecked = ReferenceEquals(cur, Themes.HelloKitty);
    }
}

public class SimpleCommand : ICommand
{
    private readonly Action _action;
    public SimpleCommand(Action action) => _action = action;

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter)
    {
        try
        {
            Console.WriteLine($"[SimpleCommand] Executing menu action at {DateTime.Now}");
            _action();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[SimpleCommand] Exception: {ex}");
            throw;
        }
    }
}
