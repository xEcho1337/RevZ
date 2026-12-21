using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RevZ.Views;

public partial class ErrorDialogView : UserControl
{
    public string Title { get; }
    public string Message { get; }
    public event EventHandler? CloseRequested;

    public ErrorDialogView() : this("Error", string.Empty) { }

    public ErrorDialogView(string title, string message)
    {
        Title = title;
        Message = message;
        InitializeComponent();
        DataContext = this;
    }

    public void FocusInitialControl() => OkButton.Focus();
    private void Close_Click(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
