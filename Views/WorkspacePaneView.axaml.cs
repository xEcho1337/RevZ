using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RevZ.Core;
using RevZ.Core.Decompilation;
using RevZ.Core.Hex;
using RevZ.Core.Patching;
using RevZ.ViewModels;
using RevZ.Views.Panels;

namespace RevZ.Views;

public partial class WorkspacePaneView : UserControl
{
    public WorkspacePaneViewModel ViewModel { get; }
    public WorkspaceViewKind SelectedView => ViewModel.SelectedView;

    public event EventHandler? SplitRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler<InstructionPatchRequestedEventArgs>? InstructionPatchRequested;

    public WorkspacePaneView()
        : this(new WorkspacePaneViewModel())
    {
    }

    public WorkspacePaneView(WorkspacePaneViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        DataContext = ViewModel;
        ViewModel.SplitRequested += (_, args) => SplitRequested?.Invoke(this, args);
        ViewModel.CloseRequested += (_, args) => CloseRequested?.Invoke(this, args);
        ViewModel.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(UpdateSelectionIndicator);
        DisassemblyView.PatchRequested += (_, args) => InstructionPatchRequested?.Invoke(this, args);
    }

    public void SelectViewKind(WorkspaceViewKind view) => ViewModel.SelectView(view);

    public void SetCanClosePane(bool canClose) => ViewModel.CanClosePane = canClose;

    public void SetIsolatedPanels(bool isolated)
    {
        PaneBorder.Classes.Set("isolated", isolated);
        UpdatePaneClip();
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

    public void SetHexDocument(HexDocument document) => HexView.SetDocument(document);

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

    public void RefreshPatchedFunctions(IEnumerable<string> names, IEnumerable<AsmInstruction> instructions,
        HexDocument document)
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

    public void ShowHexAddress(ulong address) => HexView.GoToAddress(address);

    public void BeginRename() => DecompilerView.BeginRename();

    private void PaneContent_OnSizeChanged(object? sender, SizeChangedEventArgs e)
        => UpdatePaneClip();

    private void UpdatePaneClip()
    {
        PaneContent.Clip = PaneBorder.Classes.Contains("isolated")
            ? new RectangleGeometry { Rect = new Rect(PaneContent.Bounds.Size), RadiusX = 9, RadiusY = 9 }
            : null;
    }

    private void ShowDisassembly(object? sender, RoutedEventArgs e)
        => ViewModel.SelectView(WorkspaceViewKind.Disassembly);

    private void ShowDecompiler(object? sender, RoutedEventArgs e)
        => ViewModel.SelectView(WorkspaceViewKind.Decompiler);

    private void ShowGraph(object? sender, RoutedEventArgs e)
        => ViewModel.SelectView(WorkspaceViewKind.Graph);

    private void ShowHex(object? sender, RoutedEventArgs e)
        => ViewModel.SelectView(WorkspaceViewKind.Hex);

    private void ShowStack(object? sender, RoutedEventArgs e)
        => ViewModel.SelectView(WorkspaceViewKind.Stack);

    private void SplitView(object? sender, RoutedEventArgs e)
        => ViewModel.RequestSplit();

    private void ClosePane(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ViewModel.RequestClose();
    }

    private void WorkspaceSwitcher_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right))
            return;

        ViewModel.SelectNext(e.Key == Key.Right ? 1 : -1);
        e.Handled = true;
    }

    private void WorkspaceSwitcher_OnSizeChanged(object? sender, SizeChangedEventArgs e)
        => UpdateSelectionIndicator();

    private void UpdateSelectionIndicator()
    {
        var selectedButton = GetSelectedButton();
        if (selectedButton is null || selectedButton.Bounds.Width <= 0)
            return;

        WorkspaceSelectionIndicator.Width = selectedButton.Bounds.Width;
        if (WorkspaceSelectionIndicator.RenderTransform is TranslateTransform transform)
            transform.X = selectedButton.Bounds.X;
    }

    private ToggleButton? GetSelectedButton() => ViewModel.SelectedView switch
    {
        WorkspaceViewKind.Decompiler => DecompilerSwitcherButton,
        WorkspaceViewKind.Graph => GraphSwitcherButton,
        WorkspaceViewKind.Hex => HexSwitcherButton,
        WorkspaceViewKind.Stack => StackSwitcherButton,
        _ => DisassemblySwitcherButton
    };
}
