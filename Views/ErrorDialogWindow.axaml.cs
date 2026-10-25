using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Revbro.Views;

public partial class ErrorDialogWindow : Window
{
    public string Message { get; }
    
    public ErrorDialogWindow() : this("Testing Title", "Testing Message 123")
    {
    }
    
    public ErrorDialogWindow(string title, string message)
    {
        Title = title;
        Message = message;
        DataContext = this;
        
        InitializeComponent();
        TitleBar.PointerPressed += TitleBar_PointerPressed;
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void CloseButton_Click(object? sender, RoutedEventArgs e) => Close();
    private void OkButton_Click(object? sender, RoutedEventArgs e) => Close();
}
