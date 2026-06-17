using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Revbro.Core.Elf.Parser;
using Revbro.Core.Utils;
using Revbro.Utils;

namespace Revbro.Views;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    public ObservableCollection<RecentFile> RecentFiles { get; } = [];
    public bool NoRecentFiles => RecentFiles.Count == 0;

    private string _titleBarText = "Revbro";
    public string TitleBarText
    {
        get => _titleBarText;
        set
        {
            _titleBarText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleBarText)));
        }
    }

    private ViewType _currentView = ViewType.Welcome;
    public ViewType CurrentView
    {
        get => _currentView;
        set
        {
            if (_currentView == value) return;
            _currentView = value;
            if (_currentView == ViewType.Welcome)
                TitleBarText = "Revbro";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentView)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWorkSpaceOpen)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsWelcomeOpen)));
        }
    }

    public bool IsWorkSpaceOpen => CurrentView == ViewType.Workspace;
    public bool IsWelcomeOpen => CurrentView == ViewType.Welcome;

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        RecentFiles.CollectionChanged += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoRecentFiles)));
        };
    }

    private void MinimizeWindow(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeWindow(object? sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private void Header_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount == 1)
            BeginMoveDrag(e);
    }

    private void ResizeWest(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.West, e);
    private void ResizeEast(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.East, e);
    private void ResizeSouth(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.South, e);
    private void ResizeSouthWest(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.SouthWest, e);
    private void ResizeSouthEast(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.SouthEast, e);

    public async void OpenFile(object? sender, RoutedEventArgs e)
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
    
    public async void OpenFileAndShow(object? sender, RoutedEventArgs e)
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
            var file = new RecentFile(path, parser);
            RecentFiles.Insert(0, file);
            
            TitleBarText = $"Revbro — {file.Path}";
            CurrentView = ViewType.Workspace;
        }
        catch (ElfParser.InvalidElfFile)
        {
            DialogUtils.ShowErrorAsync("Invalid file", "The selected file is not an ELF file.");
            return;
        }

        while (RecentFiles.Count > 5)
            RecentFiles.RemoveAt(RecentFiles.Count - 1);
    }

    public void ShowRecentFile(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RecentFile file })
        {
            TitleBarText = $"Revbro — {file.Path}";
            CurrentView = ViewType.Workspace;
        }
    }

    public enum ViewType
    {
        Workspace = 0,
        Welcome = 1
    }
}
