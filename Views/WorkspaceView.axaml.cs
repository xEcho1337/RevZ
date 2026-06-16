using System.Collections.ObjectModel;
using Avalonia.Controls;

namespace Revbro.Views;

public partial class WorkspaceView : UserControl
{
    public WorkspaceView()
    {
        InitializeComponent();

        FunctionsList.ItemsSource = new ObservableCollection<FunctionItem>
        {
            new("main",            "0x140001000"),
            new("_start",          "0x140001080"),
            new("__libc_csu_init", "0x140001140"),
            new("validate_input",  "0x140001200"),
            new("parse_header",    "0x140001520"),
            new("process_chunk",   "0x140001640"),
            new("xor_decrypt",     "0x140001820"),
            new("alloc_buffer",    "0x140001950"),
            new("sub_140001A80",   "0x140001A80"),
            new("sub_140001B40",   "0x140001B40"),
            new("write_output",    "0x140001C00"),
            new("sub_140001D20",   "0x140001D20"),
            new("cleanup",         "0x140001E00"),
            new("sub_140001F80",   "0x140001F80"),
        };
    }

    private void FunctionSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (FunctionsList.SelectedItem is not FunctionItem function)
            return;

        System.Console.WriteLine($"Opening {function.Name} ({function.Address})");
    }
}
