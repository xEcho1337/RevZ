using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Revbro.Core.Elf.Parser;
using Revbro.Core.Utils;
using Revbro.Utils;

namespace Revbro.Views;

public partial class MainWindow : Window
{
    public ObservableCollection<RecentFile> RecentFiles { get; } = [];
    public bool NoRecentFiles => RecentFiles.Count == 0;

    public ViewType Type = ViewType.Workspace;

    public bool IsWorkSpaceOpen => Type == ViewType.Workspace;
    public bool IsWelcomeOpen => Type == ViewType.Welcome;
    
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
            file.Show();
    }

    public enum ViewType
    {
        Workspace = 0,
        Welcome = 1
    }
}