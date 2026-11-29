using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using RevZ.Core;
using RevZ.Core.Decompilation;
using RevZ.Core.Hex;
using RevZ.Core.Patching;
using RevZ.Views.Panels;

namespace RevZ.Views;

public partial class WorkspacePaneView : UserControl, INotifyPropertyChanged
{
    private const int ViewCount = 5;
    private WorkspaceViewKind _selectedView = WorkspaceViewKind.Disassembly;

    public new event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? SplitRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler<InstructionPatchRequestedEventArgs>? InstructionPatchRequested;

    public bool IsDisassemblyOpen { get; private set; } = true;
    public bool IsDecompilerOpen { get; private set; } = true;
    public bool IsGraphOpen { get; private set; } = true;
    public bool IsHexOpen { get; private set; } = true;
    public bool IsStackOpen { get; private set; } = true;
    public bool CanClosePane { get; private set; }

    public void SetIsolatedPanels(bool isolated)
    {
        PaneBorder.Classes.Set("isolated", isolated);
        UpdatePaneClip();
    }

    private void PaneContent_OnSizeChanged(object? sender, SizeChangedEventArgs e)
        => UpdatePaneClip();

    private void UpdatePaneClip()
    {
        PaneContent.Clip = PaneBorder.Classes.Contains("isolated")
            ? new RectangleGeometry
            {
                Rect = new Rect(PaneContent.Bounds.Size),
                RadiusX = 9,
                RadiusY = 9
            }
            : null;
    }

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
        DisassemblyView.PatchRequested += (_, args) => InstructionPatchRequested?.Invoke(this, args);
    }

    public void SelectViewKind(WorkspaceViewKind view)
        => SelectView(view);

    public void SetCanClosePane(bool canClose)
    {
        if (CanClosePane == canClose)
            return;

        CanClosePane = canClose;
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

    public void SetShowInstructionBytes(bool show)
        => DisassemblyView.ShowInstructionBytes = show;

    public void SelectInstruction(ulong address)
        => DisassemblyView.SelectInstruction(address);

    public void RefreshFunction(string name)
        => DecompilerView.RefreshFunction(name);

    public void RefreshPatchedFunctions(IEnumerable<string> names, IEnumerable<AsmInstruction> instructions, HexDocument document)
    {
        DisassemblyView.RefreshInstructions(instructions);
        foreach (var name in names)
            DecompilerView.RefreshFunction(name);
        HexView.RefreshDocument(document);
    }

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
