using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RevZ.Views.Controls;
using RevZ.Core;
using RevZ.Core.Decompilation;
using RevZ.Core.Hex;
using RevZ.Core.Patching;
using RevZ.ViewModels;
using RevZ.Views.Panels;

namespace RevZ.Views;

public partial class WorkspacePaneView : UserControl
{
    private Decompiler? _decompiler;
    private int _irRequest;
    private int _stackRequest;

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
        ViewModel.PropertyChanged += (_, args) =>
        {
            Dispatcher.UIThread.Post(UpdateSelectionIndicator);

            if (args.PropertyName == nameof(WorkspacePaneViewModel.SelectedView))
                RefreshFunctionViews();
        };
        DecompilerView.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(DecompilerView.SelectedTab))
                RefreshFunctionViews();
        };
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
        _decompiler = decompiler;
        _stackRequest++;
        ViewModel.Stack.ShowStatus("Select a function to inspect its stack frame.");
        IrEditor.Text = "// Select a function";
        DecompilerView.InvertConditionals = invertConditionals;
        DecompilerView.TextWrapping = textWrapping;
        IrEditor.WordWrap = textWrapping;
        DecompilerView.SetDecompiler(decompiler);
    }

    public void SetDecompilerOptions(bool invertConditionals, bool textWrapping)
    {
        DecompilerView.InvertConditionals = invertConditionals;
        DecompilerView.TextWrapping = textWrapping;
        IrEditor.WordWrap = textWrapping;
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
    {
        DecompilerView.RefreshFunction(name);
        RefreshFunctionViews();
    }

    public void RefreshPatchedFunctions(IEnumerable<string> names, IEnumerable<AsmInstruction> instructions,
        HexDocument document)
    {
        DisassemblyView.RefreshInstructions(instructions);
        foreach (var name in names)
            DecompilerView.RefreshFunction(name);
        HexView.RefreshDocument(document);
        RefreshFunctionViews();
    }

    public void RenameFunction(string oldName, string newName)
    {
        DecompilerView.RenameFunction(oldName, newName);
        RefreshFunctionViews();
    }

    public void ShowFunction(string name)
    {
        DisassemblyView.ScrollToFunction(name);
        DecompilerView.ShowFunction(name);
    }

    public void ShowHexAddress(ulong address) => HexView.GoToAddress(address);

    public void BeginRename()
    {
        if (SelectedView == WorkspaceViewKind.Decompiler)
            DecompilerView.BeginRename();
    }

    private void FunctionTab_Click(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { DataContext: TabData tab })
            return;

        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
        {
            DecompilerView.CloseTab(tab);
            e.Handled = true;
        }
        else if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            DecompilerView.SelectTab(tab);
        }
    }

    private void CloseFunctionTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TabData tab })
            DecompilerView.CloseTab(tab);

        e.Handled = true;
    }

    private void OnIrEditorKeyDown(object? sender, KeyEventArgs e)
    {
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        if (e.Key == Key.W && e.KeyModifiers == modifier && DecompilerView.SelectedTab is { } tab)
        {
            DecompilerView.CloseTab(tab);
            IrEditor.Focus();
            e.Handled = true;
        }
    }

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

    private void ShowIr(object? sender, RoutedEventArgs e)
        => ViewModel.SelectView(WorkspaceViewKind.IR);

    private void RefreshFunctionViews()
    {
        RefreshIr();
        RefreshStack();
    }

    private async void RefreshStack()
    {
        var request = ++_stackRequest;

        if (SelectedView != WorkspaceViewKind.Stack)
            return;

        var decompiler = _decompiler;
        var tab = DecompilerView.SelectedTab;

        if (decompiler is null || tab is null)
        {
            ViewModel.Stack.ShowStatus("Select a function to inspect its stack frame.");
            return;
        }

        var name = tab.Name;
        ViewModel.Stack.ShowStatus("Analyzing stack frame... ", name);

        try
        {
            var layout = await Task.Run(() => decompiler.GetFunctionStackFrame(name));

            if (request != _stackRequest || !ReferenceEquals(_decompiler, decompiler)
                || SelectedView != WorkspaceViewKind.Stack || DecompilerView.SelectedTab?.Name != name)
                return;

            if (layout is null)
                ViewModel.Stack.ShowStatus("Stack information is unavailable for this function.", name);
            else
                ViewModel.Stack.Layout = layout;
        }
        catch (Exception error)
        {
            if (request == _stackRequest && ReferenceEquals(_decompiler, decompiler))
                ViewModel.Stack.ShowStatus($"Unable to load stack frame: {error.Message}", name);
        }
    }

    private async void RefreshIr()
    {
        if (SelectedView != WorkspaceViewKind.IR)
            return;

        var request = ++_irRequest;
        var tab = DecompilerView.SelectedTab;
        var name = tab?.Name;
        var decompiler = _decompiler;

        if (decompiler is null || name is null)
        {
            IrEditor.Text = "// Select a function";
            return;
        }

        IrEditor.Document = tab!.IrDocument;

        try
        {
            var text = await Task.Run(() => decompiler.GetFunctionIr(name));

            if (request == _irRequest && ReferenceEquals(_decompiler, decompiler))
            {
                var source = text ?? "// Function unavailable";

                if (tab.IrDocument.Text != source)
                    tab.IrDocument.Text = source;
            }
        }
        catch (Exception error)
        {
            if (request == _irRequest && ReferenceEquals(_decompiler, decompiler))
                IrEditor.Text = $"// Failed to load IR: {error.Message}";
        }
    }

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
        if (e.KeyModifiers != KeyModifiers.None)
            return;

        switch (e.Key)
        {
            case Key.Left or Key.Right:
                ViewModel.SelectNext(e.Key == Key.Right ? 1 : -1);
                e.Handled = true;
                break;
            case Key.S:
                ViewModel.RequestSplit();
                break;
        }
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
        WorkspaceViewKind.IR => IrSwitcherButton,
        WorkspaceViewKind.Hex => HexSwitcherButton,
        WorkspaceViewKind.Stack => StackSwitcherButton,
        _ => DisassemblySwitcherButton
    };

    private void OnIrEditorAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not CodeEditor editor)
            return;

        editor.WordWrap = DecompilerView.TextWrapping;
        editor.ShowLineNumbers = true;
        editor.IsReadOnly = true;
    }
}
