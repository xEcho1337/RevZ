using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Revbrrr.ViewModels;

namespace Revbrrr.Views;

public partial class ReversingWindow : Window
{
    private ReversingViewModel? _viewModel;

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
    }

    private void Header_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            BeginMoveDrag(e);
        }
    }
}
