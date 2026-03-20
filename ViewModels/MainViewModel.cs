using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Disassembler.Core.Elf;
using Disassembler.Core.Elf.Symbol;
using Disassembler.Core.Utils;
using Disassembler.Services;

namespace Disassembler.ViewModels;

public class MainViewModel : ViewModelBase
{
    public ObservableCollection<RecentFile> RecentFiles { get; } = [];
    public bool NoRecentFiles => RecentFiles.Count == 0;

    public IAsyncRelayCommand OpenFileCommand { get; }

    public MainViewModel()
    {
        OpenFileCommand = new AsyncRelayCommand(OpenFileAsync);

        RecentFiles.CollectionChanged += (_, __) =>
        {
            OnPropertyChanged(nameof(NoRecentFiles));
        };
    }

    private async Task OpenFileAsync()
    {
        var path = await FilePicker.OpenFileAsync();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!BinaryUtils.IsElf(path))
        {
            await DialogService.ShowErrorAsync("Invalid file", "The selected file is not an ELF file.");
            return;
        }

        if (RecentFiles.Any(file => file.Path == path))
        {
            return;
        }

        var file = ElfReader.Load(path);

        Console.WriteLine("Disassembling " + path + "...");
        Console.WriteLine("64 bit? " + file.Is64Bit);
        Console.WriteLine("LE? " + file.IsLittleEndian);
        Console.WriteLine("Architecture: " + file.Architecture);
        Console.WriteLine($"Entry: {file.EntryPoint:X8}");
        Console.WriteLine("Sections count: " + file.SectionHeaderCount);
        Console.WriteLine("SectionHeaderOffset: " + file.SectionHeaderOffset);
        Console.WriteLine("Section Table index: " + file.SectionNameTableIndex);
        
        foreach (var sym in file.Symbols)
        {
            if (sym.Name.Length == 0 || sym.Type != ElfSymbolType.Function) continue;

            Console.WriteLine("-------------------------------");
            Console.WriteLine($"Address: {sym.Entry.Address:X8}");
            Console.WriteLine($"NameOffset: {sym.Entry.NameOffset}");
            Console.WriteLine($"Size: {sym.Entry.Size}");
            Console.WriteLine($"Symbol: {sym.Name}");
        }
        
        RecentFiles.Add(new RecentFile(path, file));
    }
}
