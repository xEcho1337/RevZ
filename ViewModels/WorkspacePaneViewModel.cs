using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace RevZ.ViewModels;

/// <summary>
/// State for one workspace pane. It deliberately contains no Avalonia controls;
/// the view remains responsible for rendering and forwarding view-only events.
/// </summary>
public partial class WorkspacePaneViewModel : ObservableObject
{
    private const int ViewCount = 6;

    [ObservableProperty] private bool _isDisassemblyOpen = true;
    [ObservableProperty] private bool _isDecompilerOpen = true;
    [ObservableProperty] private bool _isIrOpen = true;
    [ObservableProperty] private bool _isGraphOpen = true;
    [ObservableProperty] private bool _isHexOpen = true;
    [ObservableProperty] private bool _isStackOpen = true;
    [ObservableProperty] private bool _canClosePane;
    [ObservableProperty] private WorkspaceViewKind _selectedView = WorkspaceViewKind.Disassembly;

    public bool IsDisassemblySelected => IsDisassemblyOpen && SelectedView == WorkspaceViewKind.Disassembly;
    public bool IsDecompilerSelected => IsDecompilerOpen && SelectedView == WorkspaceViewKind.Decompiler;
    public bool IsIrSelected => IsIrOpen && SelectedView == WorkspaceViewKind.IR;
    public bool IsFunctionViewSelected => IsDecompilerSelected || IsIrSelected;
    public bool IsGraphSelected => IsGraphOpen && SelectedView == WorkspaceViewKind.Graph;
    public bool IsHexSelected => IsHexOpen && SelectedView == WorkspaceViewKind.Hex;
    public bool IsStackSelected => IsStackOpen && SelectedView == WorkspaceViewKind.Stack;

    public event EventHandler? SplitRequested;
    public event EventHandler? CloseRequested;

    public void SelectView(WorkspaceViewKind view)
    {
        if (!IsViewOpen(view) || SelectedView == view)
            return;

        SelectedView = view;
    }

    public void SelectNext(int direction)
    {
        var current = (int)SelectedView;
        for (var offset = 1; offset <= ViewCount; offset++)
        {
            var next = direction > 0
                ? (current + offset) % ViewCount
                : (current - offset + ViewCount) % ViewCount;
            var candidate = (WorkspaceViewKind)next;
            if (IsViewOpen(candidate))
            {
                SelectView(candidate);
                return;
            }
        }
    }

    public void RequestSplit() => SplitRequested?.Invoke(this, EventArgs.Empty);

    public void RequestClose()
    {
        if (CanClosePane)
            CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedViewChanged(WorkspaceViewKind value) => NotifySelectionChanged();
    partial void OnIsDisassemblyOpenChanged(bool value) => NotifySelectionChanged();
    partial void OnIsDecompilerOpenChanged(bool value) => NotifySelectionChanged();
    partial void OnIsIrOpenChanged(bool value) => NotifySelectionChanged();
    partial void OnIsGraphOpenChanged(bool value) => NotifySelectionChanged();
    partial void OnIsHexOpenChanged(bool value) => NotifySelectionChanged();
    partial void OnIsStackOpenChanged(bool value) => NotifySelectionChanged();

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(IsDisassemblySelected));
        OnPropertyChanged(nameof(IsDecompilerSelected));
        OnPropertyChanged(nameof(IsIrSelected));
        OnPropertyChanged(nameof(IsFunctionViewSelected));
        OnPropertyChanged(nameof(IsGraphSelected));
        OnPropertyChanged(nameof(IsHexSelected));
        OnPropertyChanged(nameof(IsStackSelected));
    }

    private bool IsViewOpen(WorkspaceViewKind view) => view switch
    {
        WorkspaceViewKind.Disassembly => IsDisassemblyOpen,
        WorkspaceViewKind.Decompiler => IsDecompilerOpen,
        WorkspaceViewKind.IR => IsIrOpen,
        WorkspaceViewKind.Graph => IsGraphOpen,
        WorkspaceViewKind.Hex => IsHexOpen,
        WorkspaceViewKind.Stack => IsStackOpen,
        _ => false
    };
}
