using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Revbro.Core.Decompilation;
using Revbro.Core.Decompilation.x86;
using Revbro.Core.Elf;
using Revbro.Theme;

namespace Revbro.Views.Panels;

public partial class DecompilerView : UserControl, INotifyPropertyChanged
{
    private const string EmptyText = "/* Decompile a binary to get started */";

    private readonly Dictionary<string, string> _sources = [];

    private bool _editorConfigured;
    private TextEditor? _editor;
    private TabData? _selectedTab;
    private Decompiler? _decompiler;

    public ObservableCollection<TabData> Tabs { get; } = [];

    public bool InvertConditionals
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _sources.Clear();
            if (SelectedTab is not null)
                ShowFunction(SelectedTab.Name);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(InvertConditionals)));
        }
    }

    public TabData? SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (_selectedTab == value) return;
            
            _selectedTab?.IsSelected = false;
            _selectedTab = value;
            
            _selectedTab?.IsSelected = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedTab)));

            if (_editor is not null && _selectedTab is not null)
                _editor.Document = _selectedTab.Document;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public DecompilerView()
    {
        InitializeComponent();
        DataContext = this;
    }

    public void SetDecompiler(Decompiler decompiler)
    {
        _decompiler = decompiler;
        _sources.Clear();
        ClearTabs();

        var defaultFunction = decompiler.File.Functions.FirstOrDefault(
                                  f => f.Name == "main" && decompiler.Ast.GetFunctionNode(f.Name) is not null)
                              ?? decompiler.File.Functions.FirstOrDefault(
                                  f => decompiler.Ast.GetFunctionNode(f.Name) is not null);

        if (defaultFunction is not null)
            ShowFunction(defaultFunction.Name);
    }

    public TabData OpenTab(string name, TextDocument document)
    {
        var existing = Tabs.FirstOrDefault(t => t.Name == name);
        if (existing is not null)
        {
            SelectedTab = existing;
            return existing;
        }

        var tab = new TabData(name, document);
        Tabs.Add(tab);
        SelectedTab = tab;
        return tab;
    }

    public TabData OpenTab(string name, string text)
    {
        var existing = Tabs.FirstOrDefault(t => t.Name == name);
        if (existing is not null)
        {
            existing.Document.Text = text;
            SelectedTab = existing;
            return existing;
        }

        var doc = new TextDocument(text);
        var tab = new TabData(name, doc);
        Tabs.Add(tab);
        SelectedTab = tab;
        return tab;
    }

    public void ShowFunction(string name)
    {
        if (_decompiler is null)
            return;

        if (!_sources.TryGetValue(name, out var source))
        {
            source = BuildFunctionSource(name);
            _sources[name] = source;
        }

        OpenTab(name, source);
    }

    private string BuildFunctionSource(string name)
    {
        if (_decompiler is null)
            return EmptyText;

        var function = _decompiler.Ast.GetFunctionNode(name);
        if (function is null)
            return $"/* No decompiled body found for {name} */";

        try
        {
            var builder = new SourceCodeBuilder
            {
                Settings = new SourceCodeBuilderSettings { InvertConditionals = InvertConditionals },
                CIntTypes = _decompiler.File.Architecture switch
                {
                    ElfArch.x86 => CTypes.IntTypesX86,
                    ElfArch.x64 => CTypes.IntTypesX64,
                    _ => throw new NotSupportedException(
                        $"C types not implemented for {_decompiler.File.Architecture}")
                }
            };

            return builder.Build(function);
        }
        catch (Exception ex)
        {
            return $"/* Failed to decompile {name}: {ex.Message} */";
        }
    }

    private void ClearTabs()
    {
        Tabs.Clear();
        SelectedTab = null;

        if (_editor is not null)
            _editor.Text = EmptyText;
    }

    public void CloseTab(TabData tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;

        Tabs.RemoveAt(index);

        if (ReferenceEquals(SelectedTab, tab))
        {
            if (Tabs.Count > 0)
                SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
            else if (_editor is not null)
                _editor.Text = EmptyText;
        }
    }

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Border { DataContext: TabData tab })
            return;

        SelectedTab = tab;
    }

    private void CloseTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TabData tab })
            return;

        CloseTab(tab);
        e.Handled = true;
    }

    private void OnDecompilerEditorAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not TextEditor editor)
            return;

        _editor = editor;
        if (_editorConfigured)
            return;

        editor.ShowLineNumbers = true;
        
        var separator = DecompilerEditor.TextArea.LeftMargins
            .FirstOrDefault(x => x.GetType().Name.Equals("Line"));
        if (separator is Line control)
        {
            control.Stroke = Brushes.Transparent;
        }

        // DecompilerEditor.TextArea.LeftMargins.Remove(separator);

        editor.SetValue(DragDrop.AllowDropProperty, false);
        editor.TextArea.SetValue(DragDrop.AllowDropProperty, false);
        editor.TextArea.TextView.SetValue(DragDrop.AllowDropProperty, false);

        editor.TextArea.TextView.LineTransformers.Add(new DecompilerColorizer());
        editor.TextArea.ReadOnlySectionProvider = new SmartWhitespaceSectionProvider(editor.TextArea);
        editor.TextArea.TextEntering += TextArea_TextEntering;
        editor.TextArea.AddHandler(KeyDownEvent, TextArea_KeyDown, RoutingStrategies.Tunnel);

        ThemeManager.ThemeChanged -= OnThemeChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;

        _editorConfigured = true;

        if (SelectedTab is not null)
            editor.Document = SelectedTab.Document;
    }

    private void OnDecompilerEditorDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_editor == null) return;

        _editor.TextArea.TextEntering -= TextArea_TextEntering;
        _editor.TextArea.RemoveHandler(KeyDownEvent, TextArea_KeyDown);

        ThemeManager.ThemeChanged -= OnThemeChanged;

        _editor = null;
    }

    private void TextArea_TextEntering(object? sender, TextInputEventArgs e)
    {
        if (_editor == null || string.IsNullOrEmpty(e.Text)) return;

        if (!IsOnlyAllowedChars(e.Text))
        {
            e.Handled = true;
            return;
        }

        if (!IsPositionValidForWhitespace(_editor.Document, _editor.CaretOffset))
        {
            e.Handled = true;
        }
    }

    private void OnThemeChanged()
    {
        try
        {
            if (_editor == null) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _editor.TextArea.TextView.Redraw();
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[DecompilerToolView] Theme change handling failed: {ex}");
        }
    }

    private void TextArea_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_editor == null) return;

        if (e.Key is Key.Tab or Key.Enter)
        {
            if (!IsPositionValidForWhitespace(_editor.Document, _editor.CaretOffset))
            {
                e.Handled = true;
            }
        }
    }

    public static bool IsPositionValidForWhitespace(TextDocument document, int offset)
    {
        var line = document.GetLineByOffset(offset);

        if (offset >= line.EndOffset)
            return true;

        var textBefore = document.GetText(line.Offset, offset - line.Offset);
        if (textBefore.All(c => c is ' ' or '\t'))
            return true;

        var textAfter = document.GetText(offset, line.EndOffset - offset);
        if (textAfter.All(c => c is ' ' or '\t'))
            return true;

        for (var i = offset - 1; i >= line.Offset; i--)
        {
            var c = document.GetCharAt(i);
            if (c != ' ' && c != '\t')
            {
                return c is ';' or '{' or '}';
            }
        }

        return false;
    }

    private static bool IsOnlyAllowedChars(string text)
    {
        return text.All(c => c == ' ' || c == '\t' || c == '\n' || c == '\r');
    }
}

public class TabData(string name, TextDocument document) : INotifyPropertyChanged
{
    private static readonly SolidColorBrush TabActiveBg = new(Color.Parse("#0D1117"));
    private static readonly SolidColorBrush TabInactiveBg = new(Color.Parse("#161B22"));

    public string Name { get; set; } = name;
    public TextDocument Document { get; set; } = document;

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Background)));
        }
    }

    public IBrush Background => IsSelected ? TabActiveBg : TabInactiveBg;

    public event PropertyChangedEventHandler? PropertyChanged;
}

public class SmartWhitespaceSectionProvider(TextArea textArea) : IReadOnlySectionProvider
{
    private TextDocument Document => textArea.Document;

    public bool CanInsert(int offset) => true;

    public IEnumerable<ISegment> GetDeletableSegments(ISegment segment)
    {
        var startLineNum = Document.GetLineByOffset(segment.Offset).LineNumber;
        var endLineNum = Document.GetLineByOffset(segment.EndOffset).LineNumber;

        for (var i = startLineNum; i <= endLineNum; i++)
        {
            var line = Document.GetLineByNumber(i);
            var lineText = Document.GetText(line.Offset, line.Length);

            var firstCodeChar = lineText.TakeWhile(c => c is ' ' or '\t').Count();
            var lastCodeChar = lineText.Length;

            while (lastCodeChar > firstCodeChar && (lineText[lastCodeChar - 1] == ' ' || lineText[lastCodeChar - 1] == '\t'))
            {
                lastCodeChar--;
            }

            var indentStart = line.Offset;
            var indentIntersection = GetIntersection(segment, indentStart, firstCodeChar);

            if (indentIntersection != null) yield return indentIntersection;

            var trailingStart = line.Offset + lastCodeChar;
            var trailingLength = line.EndOffset - trailingStart + line.DelimiterLength;

            var trailingIntersection = GetIntersection(segment, trailingStart, trailingLength);
            if (trailingIntersection != null) yield return trailingIntersection;
        }
    }

    private static ISegment? GetIntersection(ISegment userSelection, int zoneOffset, int zoneLength)
    {
        var start = Math.Max(userSelection.Offset, zoneOffset);
        var end = Math.Min(userSelection.EndOffset, zoneOffset + zoneLength);
        return start < end ? new AllowedSegment(start, end - start) : null;
    }
}

public class AllowedSegment(int offset, int length) : ISegment
{
    public int Offset { get; } = offset;
    public int Length { get; } = length;
    public int EndOffset => Offset + Length;
}
