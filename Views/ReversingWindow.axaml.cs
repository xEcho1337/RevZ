using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Revbro.ViewModels;
using Revbro.Theme;
using Avalonia.Data;
using AvaloniaEdit.Utils;

namespace Revbro.Views;

public partial class ReversingWindow : Window
{
    private NativeMenuItem[] themesMenuItems = [];

    public ReversingWindow()
    {
        InitializeComponent();

        // Hide in-window menu on macOS (use native menu bar instead)
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var appMenu = this.FindControl<Menu>("AppMenu");
            appMenu?.IsVisible = false;
        }

        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not ReversingViewModel)
            return;

        ReversingViewModel _viewModel = (ReversingViewModel)DataContext;

        // Build a small native menu with Themes so bindings work at runtime
        var root = new NativeMenu();

        var fileSub = new NativeMenu();
        var file = new NativeMenuItem("File")
        {
            Menu = fileSub,
        };
        root.Add(file);

        var edit = new NativeMenuItem("Edit")
        {
            Menu = [],
        };
        root.Add(edit);

        var view = new NativeMenuItem("View");
        var viewSub = new NativeMenu();

        var themes_submenu = new NativeMenu();
        themesMenuItems = new NativeMenuItem[Themes.All.Length];
        for (var i = 0; i < Themes.All.Length; i++)
        {
            var theme = Themes.All[i];
            themesMenuItems[i] = new NativeMenuItem(theme.Name)
            {
                IsEnabled = true,
                IsChecked = ReferenceEquals(theme, ThemeManager.Current),
                Command = _viewModel.SetThemeCommand,
                CommandParameter = theme,
            };
        }
        themes_submenu.Items.AddRange(themesMenuItems);

        var themes = new NativeMenuItem("Themes") { Menu = themes_submenu };
        viewSub.Add(themes);

        var preferStdint = new NativeMenuItem("Prefer stdint.h types")
        {
            IsEnabled = false,
            IsChecked = _viewModel.PreferStdint,
            Command = _viewModel.TogglePreferStdintCommand,
        };
        {
            var binding = CompiledBinding.Create<ReversingViewModel, bool>(vm => vm.PreferStdint);
            binding.Source = _viewModel;
            binding.Mode = BindingMode.TwoWay;
            preferStdint.Bind(MenuItem.IsCheckedProperty, binding);
        }
        viewSub.Add(preferStdint);

        var graphItem = new NativeMenuItem("Graph Mode")
        {
            IsEnabled = true,
            //Command = new RelayCommand(() => viewModel.IsGraphMode = !_viewModel.IsGraphMode),
        };
        viewSub.Add(graphItem);

        var resetLayout = new NativeMenuItem("Reset Layout")
        {
            IsEnabled = true,
            //Command = _viewModel.ResetLayout(),
        };
        viewSub.Add(new NativeMenuItemSeparator());
        viewSub.Add(resetLayout);

        view.Menu = viewSub;
        root.Add(view);

        var help = new NativeMenuItem("Help")
        {
            Menu = [],
        };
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

            if (themesPlaceholder == null)
                return;

            // Ensure Items collection
            themesPlaceholder.Items.Clear();

            foreach (var theme in Themes.All)
            {
                var item = new MenuItem { Header = $"_{theme.Name}", Command = _viewModel.SetThemeCommand, CommandParameter = theme };
                var binding = CompiledBinding.Create<ReversingViewModel, DecompilerTheme>(vm => vm.CurrentTheme);
                binding.Source = _viewModel;
                binding.Mode = BindingMode.TwoWay;
                item.Bind(MenuItem.IsCheckedProperty, binding);

                themesPlaceholder.Items.Add(item);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ReversingWindow] Failed to populate in-window Themes submenu: {ex}");
        }
    }

    private void Header_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount == 1)
            BeginMoveDrag(e);
    }

    private void OnThemeChanged()
    {
        foreach (var theme in themesMenuItems)
            theme.IsChecked = ReferenceEquals(theme.CommandParameter, ThemeManager.Current);
    }
}
