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
using Avalonia.Svg.Skia;
using Revbro.Core.Utils;
using Revbro.Core;

namespace Revbro.Views.Panels;

public partial class DisassemblyView : UserControl
{
    private ObservableCollection<DisassemblyEntry>? _pendingItems;

    public DisassemblyView()
    {
        InitializeComponent();
    }

    public void SetItems(IEnumerable<DisassemblyEntry> items)
    {
        _pendingItems = new ObservableCollection<DisassemblyEntry>(items);

        DisassemblyList?.ItemsSource = _pendingItems;
    }

    public void ScrollToFunction(string name)
    {
        if (DisassemblyList?.Items is not System.Collections.IList items)
            return;

        foreach (var item in items)
        {
            if (item is not FunctionEntry label || label.Name != name)
                continue;

            DisassemblyList.ScrollIntoView(item);
            Dispatcher.UIThread.Post(() => AlignItemToTop(item));
            return;
        }
    }

    public void ScrollToSection(ulong address)
    {
        if (DisassemblyList?.Items is not System.Collections.IList items)
            return;

        foreach (var item in items)
        {
            if (item is not CommentEntry comment || comment.Address != address)
                continue;

            DisassemblyList.ScrollIntoView(item);
            Dispatcher.UIThread.Post(() => AlignItemToTop(item));
            return;
        }
    }

    private void AlignItemToTop(object item)
    {
        if (DisassemblyList?.Items is not System.Collections.IList items)
            return;

        var index = items.IndexOf(item);
        if (index < 0)
            return;

        var container = DisassemblyList.ContainerFromIndex(index);
        if (container == null)
            return;

        var scrollViewer = DisassemblyList.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        if (scrollViewer == null)
            return;

        var point = container.TranslatePoint(new Point(0, 0), DisassemblyList);
        if (!point.HasValue)
            return;

        var offset = scrollViewer.Offset;
        scrollViewer.Offset = new Vector(offset.X, offset.Y + point.Value.Y);
    }

    private void DisassemblyList_KeyDown(object? sender, KeyEventArgs e)
    {
        var isControl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        
        if (e.Key != Key.C || !isControl) return;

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
                    // only if ALT is pressed then copy the address
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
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

        if (string.IsNullOrEmpty(textToCopy)) return;
        
        var dataTransfer = new DataTransfer();
        dataTransfer.Add(DataTransferItem.CreateText(textToCopy));
        
        TopLevel.GetTopLevel(this)?
            .Clipboard?
            .SetDataAsync(dataTransfer);
    }

    private ScrollViewer? _scrollViewer;

    private void OnDisassemblyListAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_pendingItems != null)
            DisassemblyList.ItemsSource = _pendingItems;

        Dispatcher.UIThread.Post(FindScrollViewer);
    }

    private void FindScrollViewer()
    {
        _scrollViewer = DisassemblyList
            .GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();

        Console.WriteLine(_scrollViewer);

        if (_scrollViewer != null)
            _scrollViewer.ScrollChanged += OnScrollChanged;
    }
    
    private void OnDisassemblyListDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (ReferenceEquals(DisassemblyList, sender))
            DisassemblyList = null;
    }
    
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
    }
}
