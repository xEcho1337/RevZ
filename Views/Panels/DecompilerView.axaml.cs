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
using Revbro.Core.AI.MCP;
using Revbro.Core.Elf;
using Revbro.Core.AST;
using Revbro.Theme;

namespace Revbro.Views.Panels;

public partial class DecompilerView : UserControl, INotifyPropertyChanged
{
    private const string EmptyText = "/* Decompile a binary to get started */";

    private readonly Dictionary<string, string> _sources = [];
    private readonly Dictionary<string, Dictionary<string, string>> _stackRenames = [];

    private bool _editorConfigured;
    private bool _inlineRenameActive;
    private bool _inlineFunctionRename;
    private string _inlineRenameOriginal = string.Empty;
    private int _inlineRenameOffset;
    private SmartWhitespaceSectionProvider? _whitespaceProvider;
    private TextEditor? _editor;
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
        get;
        set
        {
            if (field == value) return;

            field?.IsSelected = false;
            field = value;

            field?.IsSelected = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedTab)));

            if (_editor is not null && field is not null)
                _editor.Document = field.Document;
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
        _stackRenames.Clear();
        _decompiler.StackRenames.Clear();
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

        _decompiler.CurrentFunctionName = name;

        if (!_sources.TryGetValue(name, out var source))
        {
            source = BuildFunctionSource(name);
            _sources[name] = source;
        }

        OpenTab(name, source);
    }

    public void RefreshFunction(string name)
    {
        if (_decompiler is null)
            return;

        _sources.Remove(name);
        var tab = Tabs.FirstOrDefault(item => item.Name == name);
        if (tab is not null)
            tab.Document.Text = BuildFunctionSource(name);
    }

    public void RenameFunction(string oldName, string newName)
    {
        var tab = Tabs.FirstOrDefault(item => item.Name == oldName);
        if (tab is null)
            return;

        _sources.Remove(oldName);
        tab.Name = newName;
        tab.OnPropertyChanged(nameof(TabData.Name));
        tab.Document.Text = BuildFunctionSource(newName);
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
                Settings = new SourceCodeBuilderSettings
                {
                    InvertConditionals = InvertConditionals,
                    StackRenames = _decompiler.StackRenames.TryGetValue(name, out var stackRenames)
                        ? stackRenames
                        : null
                },
                CIntTypes = _decompiler.File.Architecture switch
                {
                    ElfArch.x86 => CTypes.IntTypesX86,
                    ElfArch.x64 => CTypes.IntTypesX64,
                    _ => throw new NotSupportedException(
                        $"C types not implemented for {_decompiler.File.Architecture}")
                }
            };

            var source = builder.Build(function);
            if (_stackRenames.TryGetValue(name, out var renames))
            {
                foreach (var (original, replacement) in renames)
                    source = ReplaceIdentifier(source, original, replacement);
            }

            return source;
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
        _whitespaceProvider = new SmartWhitespaceSectionProvider(editor.TextArea);
        editor.TextArea.ReadOnlySectionProvider = _whitespaceProvider;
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

        if (_inlineRenameActive)
            return;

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

        if (e.Key == Key.F2)
        {
            e.Handled = true;
            BeginInlineRename();
            return;
        }

        if (_inlineRenameActive && e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelInlineRename();
            return;
        }

        if (_inlineRenameActive && e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitInlineRename();
            return;
        }

        if (e.Key is Key.Tab or Key.Enter)
        {
            if (!IsPositionValidForWhitespace(_editor.Document, _editor.CaretOffset))
            {
                e.Handled = true;
            }
        }
    }

    private void BeginInlineRename()
    {
        if (_editor is null || SelectedTab is null || _decompiler is null) return;

        if (!TryGetIdentifier(_editor.Document.Text, _editor.CaretOffset, out var name))
        {
            Utils.DialogUtils.ShowErrorAsync("Rename variable", "Place the cursor on a variable.");
            return;
        }

        if (SelectedTab is not null && name == SelectedTab.Name
            && _decompiler.Ast.GetFunctionNode(name) is not null)
        {
            _inlineFunctionRename = true;
        }

        var isRenamedStack = _stackRenames.TryGetValue(SelectedTab.Name, out var stackRenames)
                             && stackRenames.Values.Contains(name);
        var isStackSlot = name.StartsWith("stack_", StringComparison.Ordinal) || isRenamedStack;
        var function = _decompiler.Ast.GetFunctionNode(SelectedTab.Name);
        if (!_inlineFunctionRename && !isStackSlot && (function is null || !SymbolRenamer.IsRenameable(function, name)))
        {
            Utils.DialogUtils.ShowErrorAsync("Rename variable", $"'{name}' is not a renameable variable.");
            return;
        }

        var position = _editor.CaretOffset;
        if (position >= _editor.Document.Text.Length || !IsIdentifierPart(_editor.Document.GetCharAt(position)))
            position--;

        while (position > 0 && IsIdentifierPart(_editor.Document.GetCharAt(position - 1)))
            position--;

        var end = position;
        while (end < _editor.Document.TextLength && IsIdentifierPart(_editor.Document.GetCharAt(end)))
            end++;

        _inlineRenameOriginal = name;
        _inlineRenameOffset = position;
        _inlineRenameActive = true;

        _whitespaceProvider?.AllowRename = true;
        _editor.Select(position, end - position);
    }

    private void CommitInlineRename()
    {
        if (_editor is null || !_inlineRenameActive) return;

        var text = _editor.Document.Text;
        var end = _inlineRenameOffset;

        while (end < text.Length && IsIdentifierPart(text[end]))
            end++;

        var newName = text[_inlineRenameOffset..end];
        var oldName = _inlineRenameOriginal;

        _inlineRenameActive = false;
        _whitespaceProvider?.AllowRename = false;

        if (string.IsNullOrWhiteSpace(newName) || newName == oldName)
        {
            CancelInlineRename();
            return;
        }

        if (_inlineFunctionRename)
        {
            _inlineFunctionRename = false;
            ApplyFunctionRename(oldName, newName);
        }
        else
        {
            ApplyRename(oldName, newName, _inlineRenameOffset);
        }
    }

    private void CancelInlineRename()
    {
        _inlineRenameActive = false;
        _inlineFunctionRename = false;

        _whitespaceProvider?.AllowRename = false;
        if (_editor is null) return;

        var text = _editor.Document.Text;
        var end = _inlineRenameOffset;

        while (end < text.Length && IsIdentifierPart(text[end]))
            end++;
        _editor.Document.Replace(_inlineRenameOffset, end - _inlineRenameOffset, _inlineRenameOriginal);
    }

    private void ApplyFunctionRename(string oldName, string newName)
    {
        if (_decompiler is null)
            return;

        if (!_decompiler.RenameFunction(oldName, newName, out var error))
        {
            Utils.DialogUtils.ShowErrorAsync("Rename function", error);
            return;
        }

        RevbroTools.NotifyFunctionRenamed(oldName, newName);
    }

    private void ApplyRename(string oldName, string newName, int offset)
    {
        if (_editor is null || SelectedTab is null || _decompiler is null) return;
        var document = _editor.Document;
        var isRenamedStack = _stackRenames.TryGetValue(SelectedTab.Name, out var existing)
                             && existing.Values.Contains(oldName);
        if (oldName.StartsWith("stack_", StringComparison.Ordinal) || isRenamedStack)
        {
            if (ContainsIdentifierOutside(document.Text, newName, offset))
            {
                Utils.DialogUtils.ShowErrorAsync("Rename variable", $"A variable named '{newName}' already exists.");
                CancelInlineRename();
                return;
            }
            if (!_stackRenames.TryGetValue(SelectedTab.Name, out var renames))
                _stackRenames[SelectedTab.Name] = renames = [];
            var original = renames.FirstOrDefault(x => x.Value == oldName).Key;
            if (string.IsNullOrEmpty(original)) original = oldName;
            renames[original] = newName;
            if (!_decompiler.StackRenames.TryGetValue(SelectedTab.Name, out var sharedRenames))
                _decompiler.StackRenames[SelectedTab.Name] = sharedRenames = [];
            sharedRenames[original] = newName;
        }
        else
        {
            var function = _decompiler.Ast.GetFunctionNode(SelectedTab.Name);
            if (function is null)
            {
                Utils.DialogUtils.ShowErrorAsync("Rename variable", "Function not found.");
                CancelInlineRename();
                return;
            }
            if (!SymbolRenamer.TryRename(function, oldName, newName, out var renamed, out var error))
            {
                Utils.DialogUtils.ShowErrorAsync("Rename variable", error);
                CancelInlineRename();
                return;
            }
            var index = _decompiler.Ast.RootNodes.IndexOf(function);
            if (index >= 0) _decompiler.Ast.RootNodes[index] = renamed;
        }

        _sources.Remove(SelectedTab.Name);
        var result = BuildFunctionSource(SelectedTab.Name);
        SelectedTab.Document.Text = result;
        _editor.CaretOffset = Math.Min(offset, result.Length);
    }

    private static bool TryGetIdentifier(string text, int offset, out string identifier)
    {
        identifier = string.Empty;
        
        if (text.Length == 0) return false;
        
        var position = Math.Clamp(offset, 0, text.Length - 1);
        
        if (!IsIdentifierPart(text[position]) && position > 0 && IsIdentifierPart(text[position - 1]))
            position--;
        
        if (!IsIdentifierPart(text[position]))
            return false;
        
        var start = position;
        while (start > 0 && IsIdentifierPart(text[start - 1]))
            start--;
        
        var end = position + 1;
        while (end < text.Length && IsIdentifierPart(text[end]))
            end++;
        
        identifier = text[start..end];
        return identifier.Length > 0 && (char.IsLetter(identifier[0]) || identifier[0] == '_');
    }

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string ReplaceIdentifier(string text, string oldName, string newName)
    {
        var result = new System.Text.StringBuilder(text.Length);
        for (var i = 0; i < text.Length;)
        {
            if (IsIdentifierPart(text[i]))
            {
                var start = i++;
                while (i < text.Length && IsIdentifierPart(text[i])) i++;
                var token = text[start..i];
                result.Append(token == oldName ? newName : token);
            }
            else
            {
                result.Append(text[i++]);
            }
        }

        return result.ToString();
    }

    private static bool ContainsIdentifierOutside(string text, string name, int excludedOffset)
    {
        for (var i = 0; i < text.Length;)
        {
            if (!IsIdentifierPart(text[i])) { i++; continue; }
            var start = i++;
            while (i < text.Length && IsIdentifierPart(text[i])) i++;
            if (start != excludedOffset && text[start..i] == name)
                return true;
        }

        return false;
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
        return text.All(c => c is ' ' or '\t' or '\n' or '\r');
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

    public void OnPropertyChanged(string propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public class SmartWhitespaceSectionProvider(TextArea textArea) : IReadOnlySectionProvider
{
    public bool AllowRename { get; set; }

    private TextDocument Document => textArea.Document;

    public bool CanInsert(int offset) => true;

    public IEnumerable<ISegment> GetDeletableSegments(ISegment segment)
    {
        if (AllowRename)
        {
            yield return new AllowedSegment(segment.Offset, segment.Length);
            yield break;
        }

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
