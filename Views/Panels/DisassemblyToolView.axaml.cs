using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Linq;
using System.Text;
using Revbro.Core.Utils;
using Revbro.Core;
using Avalonia.Interactivity;

namespace Revbro.Views.Panels;

public partial class DisassemblyToolView : UserControl
{
    private ListBox? _disassemblyList;
    private ViewModels.ReversingViewModel? _viewModel;
    private Control? _rootControl;

    public DisassemblyToolView()
    {
        InitializeComponent();
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        ScrollToSelectedFunction();
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _rootControl = TopLevel.GetTopLevel(this) as Control;
        if (_rootControl != null)
            _rootControl.DataContextChanged += OnRootDataContextChanged;

        HookViewModel();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_rootControl != null)
            _rootControl.DataContextChanged -= OnRootDataContextChanged;

        _rootControl = null;
        UnhookViewModel();
    }

    private void OnRootDataContextChanged(object? sender, EventArgs e)
    {
        HookViewModel();
    }

    private void HookViewModel()
    {
        var rootVm = (_rootControl ?? TopLevel.GetTopLevel(this) as Control)?.DataContext
            as ViewModels.ReversingViewModel;

        if (ReferenceEquals(_viewModel, rootVm))
            return;

        UnhookViewModel();
        _viewModel = rootVm;

        if (_viewModel == null) return;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        ScrollToSelectedFunction();
    }

    private void UnhookViewModel()
    {
        if (_viewModel != null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = null;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewModels.ReversingViewModel.SelectedFunction):
                ScrollToSelectedFunction();
                return;
            case nameof(ViewModels.ReversingViewModel.SelectedSection):
                ScrollToSelectedSection();
                break;
        }
    }

    private void ScrollToSelectedFunction()
    {
        var function = _viewModel?.SelectedFunction;
        if (function == null || _disassemblyList?.Items == null)
            return;

        foreach (var item in _disassemblyList.Items)
        {
            if (item is not FunctionEntry label || label.Name != function.Name)
                continue;

            _disassemblyList.ScrollIntoView(item);
            Dispatcher.UIThread.Post(() => AlignItemToTop(item));
            break;
        }
    }

    private void ScrollToSelectedSection()
    {
        var section = _viewModel?.SelectedSection;
        if (section == null || _disassemblyList?.Items == null)
            return;

        var targetAddress = section.Header.Address > 0
            ? section.Header.Address - 1
            : section.Header.Address;

        foreach (var item in _disassemblyList.Items)
        {
            if (item is not CommentEntry comment || comment.Address != targetAddress)
                continue;

            _disassemblyList.ScrollIntoView(item);
            Dispatcher.UIThread.Post(() => AlignItemToTop(item));
            break;
        }
    }

    private void AlignItemToTop(object item)
    {
        if (_disassemblyList?.Items is not System.Collections.IList items)
            return;

        var index = items.IndexOf(item);
        if (index < 0)
            return;

        var container = _disassemblyList.ContainerFromIndex(index);
        if (container == null)
            return;

        var scrollViewer = _disassemblyList.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        if (scrollViewer == null)
            return;

        var point = container.TranslatePoint(new Point(0, 0), _disassemblyList);
        if (!point.HasValue)
            return;

        var offset = scrollViewer.Offset;
        scrollViewer.Offset = new Vector(offset.X, offset.Y + point.Value.Y);
    }

    private void DisassemblyList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || e.KeyModifiers != KeyModifiers.Control) return;

        var listBox = sender as ListBox;
        if (listBox?.SelectedItems == null || listBox.SelectedItems.Count == 0) return;

        var sb = new StringBuilder();

        var selectedEntries = listBox.SelectedItems.Cast<object>().ToList();

        foreach (var item in listBox.Items)
        {
            if (item != null && !selectedEntries.Contains(item)) continue;
            switch (item)
            {
                case InstructionEntry ins:
                    // formats as 0x00401000  mov eax, ebx  ; comment
                    sb.Append($"{ins.AddressFormatted.PadRight(12)}");
                    sb.Append($"{ins.Instruction?.Mnemonic.PadRight(8)}");

                    var operands = string.Join(", ", ins.Instruction?.Operands.Select(OperandFormatter.Format) ?? []);
                    sb.Append(operands);

                    if (ins.HasComment)
                        sb.Append($"  ; {ins.Comment}");

                    sb.AppendLine();
                    break;
                case FunctionEntry label:
                    sb.AppendLine($"{label.AddressFormatted.PadRight(12)}{label.Name}:");
                    break;
                case DataEntry data:
                    sb.AppendLine($"{data.AddressFormatted.PadRight(12)}{data.Text}");
                    break;
            }
        }

        var textToCopy = sb.ToString();

        if (!string.IsNullOrEmpty(textToCopy))
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateText(textToCopy));
            TopLevel.GetTopLevel(this)?
                .Clipboard?
                .SetDataAsync(data);
        }
    }

    private void OnDisassemblyListAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _disassemblyList = sender as ListBox;
        HookViewModel();
        ScrollToSelectedFunction();
        ScrollToSelectedSection();
    }

    private void OnDisassemblyListDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (ReferenceEquals(_disassemblyList, sender))
            _disassemblyList = null;
    }
}
