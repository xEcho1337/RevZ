using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Revbro.Core.Decompilation;
using Revbro.Core.Elf.Parser;
using Revbro.Core.Utils;
using Revbro.Utils;

namespace Revbro.Views;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    public bool IsMac { get; } = OperatingSystem.IsMacOS();

    public ObservableCollection<RecentFile> RecentFiles { get; } = [];
    public bool NoRecentFiles => RecentFiles.Count == 0;

    public string TitleBarText
    {
        get;
        set
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleBarText)));
        }
    } = "Revbro";

    public ViewType CurrentView
    {
        get;
        set
        {
            if (field == value) return;
            
            field = value;
            
            if (field == ViewType.Welcome)
                TitleBarText = "Revbro";
            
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

        if (IsMac)
        {
            WindowDecorations = WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = true;

            ResizeWest.IsVisible = false;
            ResizeEast.IsVisible = false;
            ResizeSouth.IsVisible = false;
            ResizeSouthWest.IsVisible = false;
            ResizeSouthEast.IsVisible = false;
            WindowChrome.CornerRadius = new CornerRadius(0);

            var control = this.GetControl<Border>("WindowChrome");
            control?.BorderThickness = new Thickness(0);
        }
        else
        {
            WindowDecorations = WindowDecorations.None;
        }

        DataContext = this;
        RecentFiles.CollectionChanged += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoRecentFiles)));
        };
    }

    private void MinimizeWindow(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeWindow(object? sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowChrome.CornerRadius = new CornerRadius(10);
            WindowState = WindowState.Normal;
        }
        else
        {
            WindowChrome.CornerRadius = new CornerRadius(0);
            WindowState = WindowState.Maximized;
        }
    }

    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private void Header_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount == 1)
            BeginMoveDrag(e);
    }

    private void ResizeWestHandler(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.West, e);
    private void ResizeEastHandler(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.East, e);
    private void ResizeSouthHandler(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.South, e);
    private void ResizeSouthWestHandler(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.SouthWest, e);
    private void ResizeSouthEastHandler(object? sender, PointerPressedEventArgs e) => BeginResizeDrag(WindowEdge.SouthEast, e);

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

            LoadWorkspace(file);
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
            LoadWorkspace(file);
    }

    private void LoadWorkspace(RecentFile file)
    {
        if (!file.Parser.HasRunPipeline)
        {
            file.Parser.TraversePipeline();
            var decompiler = file.Parser.GetDecompiler();
            decompiler.Disassemble();
            WorkspacePanel.SetDecompiler(decompiler);
        }

        TitleBarText = $"Revbro — {file.Path}";
        CurrentView = ViewType.Workspace;
    }

    public enum ViewType
    {
        Workspace = 0,
        Welcome = 1
    }
}
