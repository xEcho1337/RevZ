using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Revbro.Core.Elf.Parser;
using Revbro.Core.Utils;
using Revbro.Utils;

namespace Revbro.Views;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    public ObservableCollection<RecentFile> RecentFiles { get; } = [];
    public bool NoRecentFiles => RecentFiles.Count == 0;

    public ViewType CurrentView
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentView)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWorkSpaceOpen)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWelcomeOpen)));
        }
    } = ViewType.Welcome;

    public bool IsWorkSpaceOpen => CurrentView == ViewType.Workspace;
    public bool IsWelcomeOpen => CurrentView == ViewType.Welcome;

    public event PropertyChangedEventHandler? PropertyChanged;
    
    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
    }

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
        if (sender is Button { DataContext: RecentFile file })
            CurrentView = ViewType.Workspace;
        // file.Show();
    }

    public enum ViewType
    {
        Workspace = 0,
        Welcome = 1
    }
}