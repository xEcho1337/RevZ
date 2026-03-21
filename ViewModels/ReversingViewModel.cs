using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AvaloniaEdit.Document;
using Disassembler.Core;
using Disassembler.Core.Decompilation;
using Disassembler.Core.Elf;
using Disassembler.Core.Elf.Section;
using Disassembler.Core.Elf.Symbol;
using Disassembler.Core.Utils;

namespace Disassembler.ViewModels;

public class ReversingViewModel : ViewModelBase
{
    public List<ElfFunction> Functions { get; }

    private ElfFunction? _selectedFunction;
    public ElfFunction? SelectedFunction
    {
        get => _selectedFunction;
        set
        {
            if (SetProperty(ref _selectedFunction, value) && value != null)
            {
                _ = OnFunctionSelected(value);
            }
        }
    }
    
    private string _decompiledCode = string.Empty;
    public string DecompiledCode
    {
        get => _decompiledCode;
        set
        {
            if (SetProperty(ref _decompiledCode, value))
            {
                Console.WriteLine("Setting decompiled code");
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    Console.WriteLine("Updating document");
                    DecompiledCodeDocument.Text = value;
                });
            }
        }
    }

    private DisassemblyEntry? _selectedEntry;
    public DisassemblyEntry? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (SetProperty(ref _selectedEntry, value))
            {
                if (value is LabelEntry label)
                {
                    _ = OnLabelClicked(label);
                }
            }
        }
    }

    public ObservableCollection<DisassemblyEntry> LineEntries { get; }
    public Dictionary<string, List<DisassemblyEntry>> FunctionsBodies { get; }

    public TextDocument DecompiledCodeDocument { get; } = new();
    
    private readonly ElfFile _file;
    private readonly Dictionary<string, string> _cachedDecompilations;

    private readonly LlmClient _llmClient;

    public ReversingViewModel(ElfFile file, LlmClient llmClient)
    {
        _file = file;
        _llmClient = llmClient;

        Functions = file.Functions;
        LineEntries = GetEntries();
        FunctionsBodies = GetBodies();

        _cachedDecompilations = [];

        SelectedFunction = Functions.FirstOrDefault();
        DecompiledCodeDocument.Text = "/* Decompiler */";
    }
    
    private async Task OnLabelClicked(LabelEntry? label)
    {
        if (label?.Name == null) return;
        
        if (!FunctionsBodies.TryGetValue(label.Name, out var body)) return;
        
         if (_cachedDecompilations.TryGetValue(label.Name, out var cached))
         {
             DecompiledCode = cached;
             return;
         }

        var instructions = body
            .OfType<InstructionEntry>()
            .Select(i => i.Instruction)
            .ToList();

        var raw = SimpleDecompiler.Decompile(instructions, label.Name);
        var final = raw;

        if (_llmClient is { IsConfigured: true, IsEnabled: true })
        {
            try
            {
                DecompiledCode = "Refining...";
                final = await _llmClient.RefinePseudoCode(raw);
            }
            catch
            {
                final = raw;
            }
        }

        DecompiledCode = final;
        _cachedDecompilations[label.Name] = final;
    }
    
    private async Task OnFunctionSelected(ElfFunction function)
    {
    }
    
    private Dictionary<string, List<DisassemblyEntry>> GetBodies()
    {
        var dict = new Dictionary<string, List<DisassemblyEntry>>();
        
        var function = string.Empty;
        var current = new List<DisassemblyEntry>();
        
        foreach (var inst in LineEntries)
        {
            switch (inst)
            {
                case LabelEntry label:
                {
                    if (label.Name != function)
                    {
                        if (!string.IsNullOrEmpty(function))
                        {
                            dict[function] = new List<DisassemblyEntry>(current);
                            current.Clear();
                        }

                        function = label.Name;
                    }

                    break;
                }
                case InstructionEntry entry:
                    current.Add(entry);
                    break;
            }
        }
        
        return dict; 
    }

    private ObservableCollection<DisassemblyEntry> GetEntries()
    {
        var displayList = new ObservableCollection<DisassemblyEntry>();
    
        var symbolMap = _file.Symbols
            .Where(s => !string.IsNullOrEmpty(s.Name))
            .Where(s => s.Type == ElfSymbolType.Function)
            .GroupBy(s => s.Entry.Address)
            .ToDictionary(g => g.Key, g => g.First());

        ElfSection? lastSection = null;
        
        foreach (var inst in _file.Instructions)
        {
            if (symbolMap.TryGetValue(inst.Address, out var symbol))
            {
                if (inst.Section != lastSection && inst.Section != null)
                {
                    displayList.Add(new CommentEntry
                    {
                        Value = inst.Section.Name
                    });
                    lastSection = inst.Section;
                }
                
                displayList.Add(new LabelEntry { 
                    Address = symbol.Entry.Address, 
                    Name = symbol.Name 
                });
            }

            displayList.Add(new InstructionEntry
            {
                Address = inst.Address,
                Instruction = inst
            });
        }

        return displayList;
    }
    
    private static string BuildAssembly(List<DisassemblyEntry> entries)
    {
        var sb = new StringBuilder();

        foreach (var entry in entries)
        {
            if (entry is InstructionEntry inst)
            {
                if (inst.Instruction == null) continue;
                
                sb.Append(inst.Instruction.AddressFormatted);
                sb.Append(' ');
                sb.Append(inst.Instruction.Mnemonic);

                if (inst.Instruction.Operands.Count > 0)
                {
                    sb.Append(' ');
                    sb.Append(string.Join(", ", inst.Instruction.Operands.Select(o => OperandFormatter.Format(o))));
                }

                sb.AppendLine();
            }
        }

        return sb.ToString();
    }
}
