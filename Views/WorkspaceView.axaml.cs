using Avalonia.Controls;

namespace Revbro.Views;

public partial class WorkspaceView : UserControl
{
    public WorkspaceView()
    {
        InitializeComponent();
    }

    private void FunctionSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (FunctionsTree.SelectedItem is not TreeNode node)
            return;

        if (node.Kind != NodeKind.Function)
            return;

        if (node.Payload is FunctionItem item)
            DisassemblyView.ScrollToFunction(item.Name);
    }
}
