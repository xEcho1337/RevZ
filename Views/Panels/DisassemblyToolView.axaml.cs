using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using Revbro.Core.Utils;
using Revbro.Core;

namespace Revbro.Views.Panels;

public partial class DisassemblyToolView : UserControl
{
    private ListBox? _disassemblyList;
    private ObservableCollection<DisassemblyEntry>? _pendingItems;

    public DisassemblyToolView()
    {
        InitializeComponent();
    }

    public void SetItems(IEnumerable<DisassemblyEntry> items)
    {
        _pendingItems = new ObservableCollection<DisassemblyEntry>(items);

        if (_disassemblyList is not null)
            _disassemblyList.ItemsSource = _pendingItems;
    }

    public void ScrollToFunction(string name)
    {
        if (_disassemblyList?.Items is not System.Collections.IList items)
            return;

        foreach (var item in items)
        {
            if (item is not FunctionEntry label || label.Name != name)
                continue;

            _disassemblyList.ScrollIntoView(item);
            Dispatcher.UIThread.Post(() => AlignItemToTop(item));
            return;
        }
    }

    public void ScrollToSection(ulong address)
    {
        if (_disassemblyList?.Items is not System.Collections.IList items)
            return;

        foreach (var item in items)
        {
            if (item is not CommentEntry comment || comment.Address != address)
                continue;

            _disassemblyList.ScrollIntoView(item);
            Dispatcher.UIThread.Post(() => AlignItemToTop(item));
            return;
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
        if (_disassemblyList is not null && _pendingItems is not null)
            _disassemblyList.ItemsSource = _pendingItems;
    }

    private void OnDisassemblyListDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (ReferenceEquals(_disassemblyList, sender))
            _disassemblyList = null;
    }
}
