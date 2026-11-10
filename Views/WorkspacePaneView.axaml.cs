using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using RevZ.Core;
using RevZ.Core.Decompilation;
using RevZ.Core.Hex;
using RevZ.Views.Panels;

namespace RevZ.Views;

public partial class WorkspacePaneView : UserControl, INotifyPropertyChanged
{
    private const int ViewCount = 5;
    private WorkspaceViewKind _selectedView = WorkspaceViewKind.Disassembly;
    private bool _isDisassemblyOpen = true;
    private bool _isDecompilerOpen = true;
    private bool _isGraphOpen = true;
    private bool _isHexOpen = true;
    private bool _isStackOpen = true;
    private bool _canClosePane;

    public new event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? SplitRequested;
    public event EventHandler? CloseRequested;

    public bool IsDisassemblyOpen => _isDisassemblyOpen;
    public bool IsDecompilerOpen => _isDecompilerOpen;
    public bool IsGraphOpen => _isGraphOpen;
    public bool IsHexOpen => _isHexOpen;
    public bool IsStackOpen => _isStackOpen;
    public bool CanClosePane => _canClosePane;

    public bool IsDisassemblySelected => IsDisassemblyOpen && _selectedView == WorkspaceViewKind.Disassembly;
    public bool IsDecompilerSelected => IsDecompilerOpen && _selectedView == WorkspaceViewKind.Decompiler;
    public bool IsGraphSelected => IsGraphOpen && _selectedView == WorkspaceViewKind.Graph;
    public bool IsHexSelected => IsHexOpen && _selectedView == WorkspaceViewKind.Hex;
    public bool IsStackSelected => IsStackOpen && _selectedView == WorkspaceViewKind.Stack;
    public WorkspaceViewKind SelectedView => _selectedView;

    public WorkspacePaneView()
    {
        InitializeComponent();
        DataContext = this;
    }

    public void ResetTabs()
    {
        _isDisassemblyOpen = true;
        _isDecompilerOpen = true;
        _isGraphOpen = true;
        _isHexOpen = true;
        _isStackOpen = true;
        _selectedView = WorkspaceViewKind.Disassembly;
        NotifyTabsChanged();
    }

    public void SelectViewKind(WorkspaceViewKind view)
        => SelectView(view);

    public void SetCanClosePane(bool canClose)
    {
        if (_canClosePane == canClose)
            return;

        _canClosePane = canClose;
        OnPropertyChanged(nameof(CanClosePane));
    }

    public void SetDecompiler(Decompiler decompiler, bool invertConditionals, bool textWrapping)
    {
        DecompilerView.InvertConditionals = invertConditionals;
        DecompilerView.TextWrapping = textWrapping;
        DecompilerView.SetDecompiler(decompiler);
    }

    public void SetDecompilerOptions(bool invertConditionals, bool textWrapping)
    {
        DecompilerView.InvertConditionals = invertConditionals;
        DecompilerView.TextWrapping = textWrapping;
    }

    public void SetHexDocument(HexDocument document)
        => HexView.SetDocument(document);

    public Task SetDisassemblyItemsIncrementallyAsync(IReadOnlyList<DisassemblyEntry> items)
        => DisassemblyView.SetItemsIncrementallyAsync(items);

    public void SetDisassemblyItems(IEnumerable<DisassemblyEntry> items)
        => DisassemblyView.SetItems(items);

    public void RefreshFunction(string name)
        => DecompilerView.RefreshFunction(name);

    public void RenameFunction(string oldName, string newName)
        => DecompilerView.RenameFunction(oldName, newName);

    public void ShowFunction(string name)
    {
        DisassemblyView.ScrollToFunction(name);
        DecompilerView.ShowFunction(name);
    }

    public void ShowHexAddress(ulong address)
        => HexView.GoToAddress(address);

    public void BeginRename()
        => DecompilerView.BeginRename();

    private void ShowDisassembly(object? sender, RoutedEventArgs e)
        => SelectView(WorkspaceViewKind.Disassembly);

    private void ShowDecompiler(object? sender, RoutedEventArgs e)
        => SelectView(WorkspaceViewKind.Decompiler);

    private void ShowGraph(object? sender, RoutedEventArgs e)
        => SelectView(WorkspaceViewKind.Graph);

    private void ShowHex(object? sender, RoutedEventArgs e)
        => SelectView(WorkspaceViewKind.Hex);

    private void ShowStack(object? sender, RoutedEventArgs e)
        => SelectView(WorkspaceViewKind.Stack);

    private void SelectView(WorkspaceViewKind view)
    {
        if (!IsViewOpen(view))
            return;

        _selectedView = view;
        NotifySelectionChanged();
    }

    private void SplitView(object? sender, RoutedEventArgs e)
        => SplitRequested?.Invoke(this, EventArgs.Empty);

    private void ClosePane(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (CanClosePane)
            CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void WorkspaceSwitcher_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right))
            return;

        var current = (int)_selectedView;
        for (var offset = 1; offset <= ViewCount; offset++)
        {
            var next = e.Key == Key.Right
                ? (current + offset) % ViewCount
                : (current - offset + ViewCount) % ViewCount;

            if (!IsViewOpen((WorkspaceViewKind)next))
                continue;

            SelectView((WorkspaceViewKind)next);
            e.Handled = true;
            return;
        }
    }

    private void WorkspaceSwitcher_OnSizeChanged(object? sender, SizeChangedEventArgs e)
        => UpdateSelectionIndicator();

    private void NotifyTabsChanged()
    {
        OnPropertyChanged(nameof(IsDisassemblyOpen));
        OnPropertyChanged(nameof(IsDecompilerOpen));
        OnPropertyChanged(nameof(IsGraphOpen));
        OnPropertyChanged(nameof(IsHexOpen));
        OnPropertyChanged(nameof(IsStackOpen));
        NotifySelectionChanged();
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(IsDisassemblySelected));
        OnPropertyChanged(nameof(IsDecompilerSelected));
        OnPropertyChanged(nameof(IsGraphSelected));
        OnPropertyChanged(nameof(IsHexSelected));
        OnPropertyChanged(nameof(IsStackSelected));
        UpdateSelectionIndicator();
    }

    private void UpdateSelectionIndicator()
    {
        var selectedButton = GetSelectedButton();
        if (selectedButton is null || selectedButton.Bounds.Width <= 0)
            return;

        WorkspaceSelectionIndicator.Width = selectedButton.Bounds.Width;
        if (WorkspaceSelectionIndicator.RenderTransform is TranslateTransform transform)
            transform.X = selectedButton.Bounds.X;
    }

    private ToggleButton? GetSelectedButton()
    {
        return _selectedView switch
        {
            WorkspaceViewKind.Decompiler => DecompilerSwitcherButton,
            WorkspaceViewKind.Graph => GraphSwitcherButton,
            WorkspaceViewKind.Hex => HexSwitcherButton,
            WorkspaceViewKind.Stack => StackSwitcherButton,
            _ => DisassemblySwitcherButton
        };
    }

    private bool IsViewOpen(WorkspaceViewKind view)
        => view switch
        {
            WorkspaceViewKind.Disassembly => IsDisassemblyOpen,
            WorkspaceViewKind.Decompiler => IsDecompilerOpen,
            WorkspaceViewKind.Graph => IsGraphOpen,
            WorkspaceViewKind.Hex => IsHexOpen,
            WorkspaceViewKind.Stack => IsStackOpen,
            _ => false
        };

    private void OnPropertyChanged(string propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
