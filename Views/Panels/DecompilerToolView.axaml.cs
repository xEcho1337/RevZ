using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Revbrrr.Core.Decompilation;
using Revbrrr.Theme;

namespace Revbrrr.Views.Panels;

public partial class DecompilerToolView : UserControl
{
    private bool _editorConfigured;
    private AvaloniaEdit.TextEditor? _editor;

    public DecompilerToolView()
    {
        InitializeComponent();
    }

    private void OnDecompilerEditorAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not AvaloniaEdit.TextEditor editor)
            return;

        _editor = editor;
        if (_editorConfigured)
            return;

        editor.ShowLineNumbers = true;
        editor.TextArea.TextView.LineTransformers.Add(new DecompilerColorizer());
        _editorConfigured = true;
    }

    private void OnDecompilerEditorDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (ReferenceEquals(_editor, sender))
            _editor = null;
    }
}
