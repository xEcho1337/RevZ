using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Revbro.Views;

public partial class ToolConfirmationWindow : Window
{
    public string Message { get; }

    public ToolConfirmationWindow() : this("Testing Title", "Testing Message")
    {
    }
    
    public ToolConfirmationWindow(string title, string message)
    {
        Title = title;
        Message = message;
        DataContext = this;
        InitializeComponent();
        TitleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
                BeginMoveDrag(e);
        };
    }

    private void Allow_Click(object? sender, RoutedEventArgs e) => Close(true);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
