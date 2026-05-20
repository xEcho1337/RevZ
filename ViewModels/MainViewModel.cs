using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Revbrrr.Core.Decompilation.Function;
using Revbrrr.Core.Elf;
using Revbrrr.Core.Utils;
using Revbrrr.Utils;

namespace Revbrrr.ViewModels;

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
        {
            return;
        }

        if (!BinaryUtils.IsElf(path))
        {
            await DialogUtils.ShowErrorAsync("Invalid file", "The selected file is not an ELF file.");
            return;
        }

        if (RecentFiles.Any(file => file.Path == path))
        {
            return;
        }

        var file = ElfReader.Load(path);

        Console.WriteLine("Disassembling " + path + "...");
        RecentFiles.Add(new RecentFile(path, file));
    }
}
