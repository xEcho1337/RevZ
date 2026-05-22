using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Revbro.Core;
using Revbro.Core.Elf;
using Revbro.Core.Elf.Section;
using Revbro.Core.Elf.Symbol;
using Revbro.Core.Utils;
using Revbro.Core.Decompilation;
using Revbro.Core.Llm;
using Revbro.Theme;

namespace Revbro.ViewModels;

public partial class ReversingViewModel : ViewModelBase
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
                if (value is FunctionEntry label)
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
    
    private readonly ElfFile _file;
    private readonly Dictionary<ulong, List<InstructionEntry>> _functionBodies;
    private readonly Dictionary<string, string> _cachedDecompilations;
    private int _decompileVersion;

    public bool IsGraphMode { get; set; }

    private DecompilerTheme _currentTheme;
    public DecompilerTheme CurrentTheme
    {
        get => _currentTheme;
        set
        {
            if (ReferenceEquals(_currentTheme, value)) return;

            _currentTheme = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOceanTheme));
            OnPropertyChanged(nameof(IsGithubDarkTheme));
            OnPropertyChanged(nameof(IsHelloKittyTheme));

            if (!ReferenceEquals(ThemeManager.Current, value))
                ThemeManager.Current = value;
        }
    }

    public bool IsOceanTheme
    {
        get => ReferenceEquals(CurrentTheme, Themes.Ocean);
        set { if (value) CurrentTheme = Themes.Ocean; }
    }

    public bool IsGithubDarkTheme
    {
        get => ReferenceEquals(CurrentTheme, Themes.GitHubDark);
        set { if (value) CurrentTheme = Themes.GitHubDark; }
    }

    public bool IsHelloKittyTheme
    {
        get => ReferenceEquals(CurrentTheme, Themes.HelloKitty);
        set { if (value) CurrentTheme = Themes.HelloKitty; }
    }

    // Commands for in-window menu fallback
    public System.Windows.Input.ICommand SetOceanThemeCommand { get; }
    public System.Windows.Input.ICommand SetGithubDarkThemeCommand { get; }
    public System.Windows.Input.ICommand SetHelloKittyThemeCommand { get; }

    private readonly LlmClient _llmClient;
    public LlmClient LlmClient => _llmClient;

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

        _cachedDecompilations = new Dictionary<string, string>();
        
        // Initialize commands
        SetOceanThemeCommand = new RelayCommand(() => CurrentTheme = Themes.Ocean);
        SetGithubDarkThemeCommand = new RelayCommand(() => CurrentTheme = Themes.GitHubDark);
        SetHelloKittyThemeCommand = new RelayCommand(() => CurrentTheme = Themes.HelloKitty);

        // Sync initial theme with global manager
        _currentTheme = ThemeManager.Current;
        ThemeManager.ThemeChanged += OnThemeManagerChanged;

        DockFactory = new DockFactory(this);
        
        Layout = DockFactory.CreateLayout();
        DockFactory.InitLayout(Layout);

        SelectedFunction = Functions.FirstOrDefault();
        DecompiledCodeDocument.Text = "/* Decompiler */";
    }
    
    private async Task OnLabelClicked(FunctionEntry? label)
    {
        if (label?.Name == null) return;
        await DecompileFunctionAsync(label.Address, label.Name);
    }

    private void OnThemeManagerChanged()
    {
        var t = ThemeManager.Current;
        if (ReferenceEquals(_currentTheme, t)) return;
        _currentTheme = t;
        OnPropertyChanged(nameof(CurrentTheme));
        OnPropertyChanged(nameof(IsOceanTheme));
        OnPropertyChanged(nameof(IsGithubDarkTheme));
        OnPropertyChanged(nameof(IsHelloKittyTheme));
    }
    
    [RelayCommand]
    public void ResetLayout()
    {
        Layout = DockFactory.CreateLayout();
        DockFactory.InitLayout(Layout);
    }

    [RelayCommand]
    private void OpenFile()
    {
        // TODO
    }

    [RelayCommand]
    private void ToggleFunctionsDock()
    {
        DockFactory.FunctionsTool.IsOpen = !DockFactory.FunctionsTool.IsOpen;
    }
    
    [RelayCommand]
    private void ToggleSectionsDock()
    {
        DockFactory.SectionsTool.IsOpen = !DockFactory.SectionsTool.IsOpen;
    }
    
    [RelayCommand]
    private void ToggleCodeDock()
    {
        DockFactory.DecompTool.IsOpen = !DockFactory.DecompTool.IsOpen;
    }
    
    [RelayCommand]
    private void ToggleAsmDock()
    {
        DockFactory.DisasmTool.IsOpen = !DockFactory.DisasmTool.IsOpen;
    }
    
    [RelayCommand]
    private void ToggleChatDock()
    {
        DockFactory.ChatTool.IsOpen = !DockFactory.ChatTool.IsOpen;
    }
    
    private async Task OnFunctionSelected(ElfFunction function)
    {
        if (!_functionBodies.TryGetValue(function.Address, out var body))
        {
            DecompiledCode = $"/* No instructions found for {function.Name} at 0x{function.Address:X} */";
            return;
        }

        var instructions = body
            .Select(e => e.Instruction)
            .ToList();

        var blocks = ControlFlowGraphBuilder.Build(instructions);
        await DecompileFunctionAsync(function.Address, function.Name);
    }

    private async Task DecompileFunctionAsync(ulong address, string functionName)
    {
        var version = ++_decompileVersion;

        try
        {
            if (!_functionBodies.TryGetValue(address, out var body))
            {
                DecompiledCode = $"/* No disassembly body found for {functionName} at 0x{address:X} */";
                return;
            }

            if (_cachedDecompilations.TryGetValue(functionName, out var cached))
            {
                DecompiledCode = cached;
                return;
            }

            var instructions = body
                .Select(i => i.Instruction)
                .ToList();

            if (instructions.Count == 0)
            {
                DecompiledCode = $"/* No instructions found for {functionName} at 0x{address:X} */";
                return;
            }

            DecompiledCode = $"/* Decompiling {functionName}... */";

            var raw = SimpleDecompiler.Decompile(_file, instructions, functionName);

            if (version != _decompileVersion) return;

            DecompiledCode = raw;
            _cachedDecompilations[functionName] = raw;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Decompilation failed for {functionName} @ 0x{address:X}");
            Console.Error.WriteLine(ex);

            if (version != _decompileVersion) return;

            DecompiledCode =
                $"/* Decompilation error for {functionName} @ 0x{address:X}\n" +
                $"{ex}\n" +
                "*/";
        }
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

                displayList.Add(new CommentEntry { Address = section.Header.Address - 1, Value = section.Name });

                var addressSet = instructions.Select(i => i.Address).ToHashSet();
                var jumpedAddresses = GetJumpsDestinations(instructions, addressSet);
                
                foreach (var inst in instructions)
                {
                    if (jumpedAddresses.Contains(inst.Address))
                    {
                        displayList.Add(new LabelEntry
                        {
                            Address = inst.Address,
                            Name = $"LABEL_{inst.Address:X}"
                        });
                    }
                    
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
            displayList.Add(new FunctionEntry
            {
                Address = func.Address,
                Name = func.Name
            });
        }
        
        var sortedList = displayList
            .OrderBy(e => e.Address)
            .ThenBy(e => e is FunctionEntry ? 0 : 1) 
            .ToList();

        return new ObservableCollection<DisassemblyEntry>(sortedList);
    }

    private List<ulong> GetJumpsDestinations(List<Instruction> instructions, HashSet<ulong> addressSet)
    {
        var addresses = new List<ulong>();
        
        foreach (var instruction in instructions)
        {
            if (!SimpleDecompiler.IsJumpMnemonic(instruction)) continue;
            if (!SimpleDecompiler.TryGetJumpTarget(instruction, addressSet, out var target)) continue;
            
            addresses.Add(target);
        }
        
        return addresses;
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
