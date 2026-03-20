using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Disassembler.Core.Elf;

namespace Disassembler.ViewModels;

public class ReversingViewModel(ElfFile file) : ViewModelBase
{
    public List<ElfFunction> Functions { get; } = file.Functions;
    public ElfFunction? SelectedFunction => file.Functions.Count > 0 ? file.Functions[0] : null;
    public ObservableCollection<DisassemblyEntry> LineEntries => GetEntries();

    public string DecompiledCode => "TODO();";

    private ObservableCollection<DisassemblyEntry> GetEntries()
    {
        var displayList = new ObservableCollection<DisassemblyEntry>();
    
        var symbolMap = file.Symbols
            .Where(s => !string.IsNullOrEmpty(s.Name))
            .GroupBy(s => s.Entry.Address)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var inst in file.Instructions)
        {
            if (symbolMap.TryGetValue(inst.Address, out var symbol))
            {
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
}
