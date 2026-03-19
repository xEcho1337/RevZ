using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Disassembler.Services;

namespace Disassembler.ViewModels;
 
public partial class MainWindowViewModel : ViewModelBase
{
    private readonly IFilePickerService _filePickerService;

    public ObservableCollection<string> RecentFiles { get; } =
    [
        "test1",
        "crackme",
    ];

    public IAsyncRelayCommand OpenFileCommand { get; }

    public MainWindowViewModel() : this(new NullFilePickerService())
    {
    }

    public MainWindowViewModel(IFilePickerService filePickerService)
    {
        _filePickerService = filePickerService;
        OpenFileCommand = new AsyncRelayCommand(OpenFileAsync);
    }

    private async Task OpenFileAsync()
    {
        var path = await _filePickerService.OpenFileAsync();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var fileName = Path.GetFileName(path);
        if (!RecentFiles.Contains(fileName))
        {
            RecentFiles.Insert(0, fileName);
        }
    }
}
