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
using Revbro.Core.Decompilation;
using Revbro.Core.Elf;
using Revbro.Core.Elf.Section;
using Revbro.Core.Llm;
using Revbro.Core.Utils;
using Revbro.Theme;

namespace Revbro.ViewModels;

public partial class ReversingViewModel : ViewModelBase
{
    public List<ElfFunction> Functions { get; }
    public List<ElfSection> Sections { get; }

    private ElfFunction _selectedFunction;
    public ElfFunction SelectedFunction
    {
        get => _selectedFunction;
        set
        {
            if (SetProperty(ref _selectedFunction, value) && value != null)
                _ = OnFunctionSelected(value);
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
            if (!SetProperty(ref _decompiledCode, value))
                return;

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
                //if (value is FunctionEntry label)
                //    _ = OnLabelClicked(label);
            }
        }
    }
    public ObservableCollection<DisassemblyEntry> AsmLines { get; }
    public TextDocument DecompiledCodeDocument { get; } = new();

    private DecompilerTheme _currentTheme = ThemeManager.Current;
    public DecompilerTheme CurrentTheme
    {
        get => _currentTheme;
        set
        {
            if (ReferenceEquals(_currentTheme, value))
                return;

            ThemeManager.Current = value;
            _currentTheme = value;
            OnPropertyChanged();
        }
    }

    private bool _preferStdint;
    public bool PreferStdint
    {
        get => _preferStdint;
        set
        {
            _preferStdint = value;
            OnPropertyChanged();

            // Invalidate cache, as we need to rebuild the
            // source code with "new" types.
            _cachedDecompilations.Clear();

            // Redraw current function
            _ = OnFunctionSelected(_selectedFunction);
        }
    }

    public IRootDock Layout { get; set; }
    public DockFactory DockFactory { get; init; }

    public bool IsGraphMode { get; set; }

    const byte MAX_CACHED_DECOMPILATION = 5;
    // Dictionary<function name, string of pseudo code>
    private readonly Dictionary<string, string> _cachedDecompilations = [];

    private readonly Decompiler _decompiler;
    public LlmClient LlmClient { get; init; }

    public ReversingViewModel(Decompiler decompiler, LlmClient llmClient)
    {
        _decompiler = decompiler;
        LlmClient = llmClient;

        Functions = _decompiler.File.GetFunctions()
            .OrderBy(x => x.Name)
            .ToList();

        Sections = _decompiler.File.Sections
            .Where(s => s.Header.Size != 0)
            .OrderBy(s => s.Header.Address)
            .ToList();

        _selectedFunction = Functions.Find(f => f.Name == "main") ?? Functions[0];
        _ = OnFunctionSelected(_selectedFunction);

        DockFactory = new DockFactory(this);
        Layout = DockFactory.CreateLayout();
        DockFactory.InitLayout(Layout);

        AsmLines = GetAsmLines();
    }

    private async Task OnFunctionSelected(ElfFunction function)
    {
        if (_cachedDecompilations.TryGetValue(function.Name, out var cached_code))
        {
            DecompiledCode = cached_code;
            return;
        }

        var func = _decompiler.Ast.GetFunctionNode(function.Name);
        if (func == null)
        {
            DecompiledCode = $"/* No disassembly body found for {function.Name} at 0x{function.Address:X} */";
            return;
        }

        var pseudo_code = new SourceCodeBuilder()
        {
            Settings = new() { PreferStdintTypes = _preferStdint },
            CIntTypes = _decompiler.File.Architecture switch
            {
                ElfArch.x64 => Core.Decompilation.x86.CTypes.IntTypes_x64,
                _ => throw new NotImplementedException("CIntTypes not implemented"),
            }
        }.Build(func);

        if (_cachedDecompilations.Count == MAX_CACHED_DECOMPILATION)
        {
            var to_remove = _cachedDecompilations.First().Key;
            _cachedDecompilations.Remove(to_remove);
        }
        _cachedDecompilations[function.Name] = pseudo_code;

        DecompiledCode = pseudo_code;
    }

    private ObservableCollection<DisassemblyEntry> GetAsmLines()
    {
        var displayList = new List<DisassemblyEntry>();

        var sections = _decompiler.File.Sections
            .Where(s => s.Header.Size != 0)
            .ToList();

        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];

            var isExec = (section.Header.Flags & 0x4) != 0;
            if (isExec)
            {
                displayList.Add(new CommentEntry { Address = section.Header.Address - 1, Value = section.Name });

                foreach (var (func, instructions) in _decompiler.Asm)
                {
                    if (func.SectionIndex != i)
                        continue;

                    displayList.AddRange(
                        instructions.Select(i => new InstructionEntry
                        {
                            Address = i.Address,
                            Instruction = i
                        })
                    );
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

                displayList.AddRange(BuildDataEntries(section));
            }
        }

        foreach (var func in Functions)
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

        return new(sortedList);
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
                var escaped = TextEscaper.StringLiteral(text);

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


    [RelayCommand]
    public void SetTheme(DecompilerTheme theme)
    {
        CurrentTheme = theme;
    }

    [RelayCommand]
    private void TogglePreferStdint()
    {
        PreferStdint = !_preferStdint;
    }

    [RelayCommand]
    private void OpenFile()
    {
        // TODO
    }

    [RelayCommand]
    public void ResetLayout()
    {
        Layout = DockFactory.CreateLayout();
        DockFactory.InitLayout(Layout);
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
}
