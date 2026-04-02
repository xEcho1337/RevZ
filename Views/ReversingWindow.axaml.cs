using System;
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
