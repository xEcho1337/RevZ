using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Dock.Model.Mvvm;
using Revbrrr.Core;
using Revbrrr.Core.Elf;
using Revbrrr.Core.Elf.Section;
using Revbrrr.Core.Elf.Symbol;
using Revbrrr.Core.Utils;
using Revbrrr.Core.Decompilation;
using Revbrrr.ViewModels.Panels;

namespace Revbrrr.ViewModels;

public class ReversingViewModel : ViewModelBase
{
    public List<ElfFunction> Functions { get; }
    public List<ElfSection> Sections { get; }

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

    private ElfSection? _selectedSection;
    public ElfSection? SelectedSection
    {
        get => _selectedSection;
        set => SetProperty(ref _selectedSection, value);
    }
    
    private string _decompiledCode = string.Empty;
    public string DecompiledCode
    {
        set
        {
            if (!SetProperty(ref _decompiledCode, value)) return;
            
            Avalonia.Threading.Dispatcher.UIThread.Post(() => DecompiledCodeDocument.Text = value);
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
    public TextDocument DecompiledCodeDocument { get; } = new();

    public IRootDock Layout { get; set; }
    public DockFactory DockFactory { get; }
    public ControlFlowGraphToolViewModel? ControlFlowGraphTool { get; set; }
    
    private readonly ElfFile _file;
    private readonly Dictionary<ulong, List<InstructionEntry>> _functionBodies;
    private readonly Dictionary<string, string> _cachedDecompilations;

    private readonly LlmClient _llmClient;

    public ReversingViewModel(ElfFile file, LlmClient llmClient)
    {
        _file = file;
        _llmClient = llmClient;

        Functions = file.Functions.OrderBy(x => x.Name).ToList();
        Sections = file.Sections
            .Where(s => s.Header.Size != 0)
            .OrderBy(s => s.Header.Address)
            .ToList();
        LineEntries = GetEntries();
        _functionBodies = GetBodies();

        _cachedDecompilations = [];
        
        DockFactory = new DockFactory(this);
        
        Layout = DockFactory.CreateLayout();
        DockFactory.InitLayout(Layout);

        SelectedFunction = Functions.FirstOrDefault();
        DecompiledCodeDocument.Text = "/* Decompiler */";
    }
    
    private async Task OnLabelClicked(LabelEntry? label)
    {
        if (label?.Name == null) return;
        
        if (!_functionBodies.TryGetValue(label.Address, out var body)) return;
        
         if (_cachedDecompilations.TryGetValue(label.Name, out var cached))
         {
             DecompiledCode = cached;
             return;
         }

        var instructions = body
            .Select(i => i.Instruction)
            .ToList();

        var raw = SimpleDecompiler.Decompile(_file, instructions, label.Name);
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

    public bool IsGraphMode { get; set; }
    
    public void ResetLayoutCommand()
    {
        Layout = DockFactory.CreateLayout();
        DockFactory.InitLayout(Layout);
    }

    public void OpenFileCommand()
    {
        
    }
    
    private async Task OnFunctionSelected(ElfFunction function)
    {
        if (!_functionBodies.TryGetValue(function.Address, out var body))
        {
            ControlFlowGraphTool?.LoadFromBlocks([]);
            return;
        }

        var instructions = body
            .Select(e => e.Instruction)
            .ToList();

        var blocks = Core.Decompilation.ControlFlowGraphBuilder.Build(instructions);
        ControlFlowGraphTool?.LoadFromBlocks(blocks);
    }
    
    private Dictionary<ulong, List<InstructionEntry>> GetBodies()
    {
        var dict = new Dictionary<ulong, List<InstructionEntry>>();

        var functionsByAddress = _file.Functions
            .OrderBy(f => f.Address)
            .ToList();

        var instructionEntries = LineEntries
            .OfType<InstructionEntry>()
            .OrderBy(e => e.Address)
            .ToList();

        for (var i = 0; i < functionsByAddress.Count; i++)
        {
            var func = functionsByAddress[i];
            var start = func.Address;
            var end = i + 1 < functionsByAddress.Count
                ? functionsByAddress[i + 1].Address
                : ulong.MaxValue;

            var body = instructionEntries
                .Where(e => e.Address >= start && e.Address < end)
                .ToList();

            if (body.Count > 0)
                dict[start] = body;
        }

        return dict;
    }

    private ObservableCollection<DisassemblyEntry> GetEntries()
    {
        var displayList = new List<DisassemblyEntry>();
    
        var symbolMap = _file.Symbols
            .Where(s => !string.IsNullOrEmpty(s.Name))
            .Where(s => s.Type == ElfSymbolType.Function)
            .GroupBy(s => s.Entry.Address)
            .ToDictionary(g => g.Key, g => g.First());

        var sections = _file.Sections
            .Where(s => s.Header.Size != 0)
            .OrderBy(s => s.Header.Address)
            .ToList();

        foreach (var section in sections)
        {
            var isExec = (section.Header.Flags & 0x4) != 0;
            if (isExec)
            {
                var instructions = _file.Instructions
                    .Where(i => i.Section == section)
                    .OrderBy(i => i.Address)
                    .ToList();

                if (instructions.Count == 0)
                    continue;

                displayList.Add(new CommentEntry { Address = section.Header.Address-1, Value = section.Name });

                foreach (var inst in instructions)
                {
                    displayList.Add(new InstructionEntry
                    {
                        Address = inst.Address,
                        Instruction = inst
                    });
                }
            }
            else
            {
                if (section.Header.Address == 0 || section.Data.Length == 0)
                    continue;

                var commentAddress = section.Header.Address > 0
                    ? section.Header.Address - 1
                    : section.Header.Address;
                displayList.Add(new CommentEntry
                {
                    Address = commentAddress,
                    Value = $"{section.Name} (data)"
                });

                foreach (var entry in BuildDataEntries(section))
                    displayList.Add(entry);
            }
        }

        foreach (var func in _file.Functions)
        {
            displayList.Add(new LabelEntry
            {
                Address = func.Address,
                Name = func.Name
            });
        }
        
        var sortedList = displayList
            .OrderBy(e => e.Address)
            .ThenBy(e => e is LabelEntry ? 0 : 1) 
            .ToList();

        return new ObservableCollection<DisassemblyEntry>(sortedList);
    }

    private static IEnumerable<DataEntry> BuildDataEntries(ElfSection section)
    {
        var data = section.Data;
        var baseAddress = section.Header.Address;
        var offset = 0;

        while (offset < data.Length)
        {
            if (BinaryUtils.TryReadString(data, (uint)offset, out var text) && text.Length > 0)
            {
                var consumed = text.Length + 1;
                var escaped = EscapeStringLiteral(text);
                
                yield return new DataEntry
                {
                    Address = baseAddress + (ulong)offset,
                    Text = $".string \"{escaped}\"",
                    IsString = true
                };

                offset += consumed;
                continue;
            }

            var count = Math.Min(16, data.Length - offset);
            var bytes = new StringBuilder();

            for (var i = 0; i < count; i++)
            {
                if (i > 0) bytes.Append(", ");
                bytes.Append($"0x{data[offset + i]:X2}");
            }

            yield return new DataEntry
            {
                Address = baseAddress + (ulong)offset,
                Text = $".byte {bytes}",
                IsString = false
            };

            offset += count;
        }
    }

    private static string EscapeStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\':
                    sb.Append(@"\\");
                    break;
                case '"':
                    sb.Append("\\\"");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                case '\0':
                    sb.Append("\\0");
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        return sb.ToString();
    }
}
