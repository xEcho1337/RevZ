using System;
using System.Linq;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Disassembler.Core;
using Disassembler.Core.Decompilation;
using Disassembler.Core.Utils;
using Disassembler.ViewModels;

namespace Disassembler.Views;

public partial class ReversingWindow : Window
{
    public ReversingWindow()
    {
        InitializeComponent();
        
        var editor = this.FindControl<AvaloniaEdit.TextEditor>("DecompilerEditor");

        if (editor == null)
        {
            Console.WriteLine("No editor found!");
            return;
        }
        
        editor.ShowLineNumbers = true;
        editor.TextArea.TextView.LineTransformers.Add(new DecompilerColorizer());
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
