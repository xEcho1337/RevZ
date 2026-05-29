using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Revbro.Core.Decompilation.Function;
using Revbro.Core.Elf;
using Revbro.Core.Utils;
using Revbro.Utils;

namespace Revbro.ViewModels;

public class MainViewModel : ViewModelBase
{
    public ObservableCollection<RecentFile> RecentFiles { get; } = [];
    public bool NoRecentFiles => RecentFiles.Count == 0;

    public IAsyncRelayCommand OpenFileCommand { get; }

    public MainViewModel()
    {
        OpenFileCommand = new AsyncRelayCommand(OpenFileAsync);
        FunctionResolver.ReadSignatures();

        RecentFiles.CollectionChanged += (_, __) =>
        {
            OnPropertyChanged(nameof(NoRecentFiles));
        };
    }

    private async Task OpenFileAsync()
    {
        var path = await FileUtils.OpenFileAsync();
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (RecentFiles.Any(file => file.Path == path))
            return;

        try
        {
            var file = ElfReader.Load(path);

            Console.WriteLine($"Disassembling {path}...");
            RecentFiles.Add(new RecentFile(path, file));
        }
        catch (ElfReader.InvalidElfFile)
        {
            await DialogUtils.ShowErrorAsync("Invalid file", "The selected file is not an ELF file.");
            return;
        }
    }
}
