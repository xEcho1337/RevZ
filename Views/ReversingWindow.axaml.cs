using System;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Disassembler.Core;
using Disassembler.Core.Decompilation;
using Disassembler.Core.Utils;
using Disassembler.ViewModels;

namespace Disassembler.Views;

public partial class ReversingWindow : Window
{
    private ListBox? _disassemblyList;
    private ReversingViewModel? _viewModel;

    public ReversingWindow()
    {
        InitializeComponent();
        
        _disassemblyList = this.FindControl<ListBox>("DisassemblyList");
        var editor = this.FindControl<AvaloniaEdit.TextEditor>("DecompilerEditor");

        if (editor == null)
        {
            Console.WriteLine("No editor found!");
            return;
        }
        
        editor.ShowLineNumbers = true;
        editor.TextArea.TextView.LineTransformers.Add(new DecompilerColorizer());

        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel != null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = DataContext as ReversingViewModel;

        if (_viewModel != null)
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        ScrollToSelectedFunction();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ReversingViewModel.SelectedFunction))
            return;

        ScrollToSelectedFunction();
    }

    private void ScrollToSelectedFunction()
    {
        var function = _viewModel?.SelectedFunction;
        if (function == null || _disassemblyList?.Items == null)
            return;

        foreach (var item in _disassemblyList.Items)
        {
            if (item is not LabelEntry label || label.Name != function.Name)
                continue;

            _disassemblyList.ScrollIntoView(item);
            Dispatcher.UIThread.Post(() => AlignItemToTop(item));
            break;
        }
    }

    private void AlignItemToTop(object item)
    {
        if (_disassemblyList == null)
            return;

        if (_disassemblyList.Items is not System.Collections.IList items)
            return;

        var index = items.IndexOf(item);
        if (index < 0)
            return;

        var container = _disassemblyList.ItemContainerGenerator.ContainerFromIndex(index);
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
                {
                    // formats as 0x00401000  mov eax, ebx  ; comment
                    sb.Append($"{ins.AddressFormatted.PadRight(12)}");
                    sb.Append($"{ins.Instruction?.Mnemonic.PadRight(8)}");
                            
                    var operands = string.Join(", ", ins.Instruction?.Operands.Select(OperandFormatter.Format) ?? []);
                    sb.Append(operands);

                    if (ins.Instruction is { HasComment: true })
                        sb.Append($"  ; {ins.Instruction.Comment}");

                    sb.AppendLine();
                    break;
                }
                case LabelEntry label:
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
            GetTopLevel(this)?
                .Clipboard?
                .SetTextAsync(textToCopy);
        }
    }
}
