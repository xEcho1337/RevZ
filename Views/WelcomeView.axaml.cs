using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Revbro.Core.Elf.Parser;
using Revbro.Core.Utils;
using Revbro.Utils;

namespace Revbro.Views;

public partial class WelcomeView : UserControl, INotifyPropertyChanged
{
    public ObservableCollection<RecentFile> RecentFiles { get; } = [];
    public bool NoRecentFiles => RecentFiles.Count == 0;
    
    public WelcomeView()
    {
        InitializeComponent();
        DataContext = this;
        RecentFiles.CollectionChanged += OnRecentFilesChanged;
    }

    public bool HasRecentFiles => RecentFiles.Count > 0;

    private void OnRecentFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRecentFiles)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoRecentFiles)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private async void OpenFile(object? sender, RoutedEventArgs e)
    {
        var path = await FileUtils.OpenFileAsync();
        
        if (string.IsNullOrWhiteSpace(path))
            return;

        var existing = RecentFiles.FirstOrDefault(file => file.Path == path);
        if (existing is not null)
            RecentFiles.Remove(existing);

        try
        {
            var parser = new ElfParser(path);
            RecentFiles.Insert(0, new RecentFile(path, parser));
        }
        catch (ElfParser.InvalidElfFile)
        {
            DialogUtils.ShowErrorAsync("Invalid file", "The selected file is not an ELF file.");
            return;
        }
        
        while (RecentFiles.Count > 5)
            RecentFiles.RemoveAt(RecentFiles.Count - 1);
    }

    private void ShowRecentFile(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RecentFile })
            return;

        if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
            mainWindow.CurrentView = MainWindow.ViewType.Workspace;
    }
}