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
using Avalonia.Threading;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.AI.MCP;
using RevZ.Core.Elf;
using RevZ.Core.AST;
using RevZ.Rename;
using RevZ.Theme;

namespace RevZ.Views.Panels;

public partial class DecompilerView : UserControl, INotifyPropertyChanged
{
    private const string EmptyText = "// Select a function";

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

    private InlineRenameSession? _rename;
    public event EventHandler<RenameResult>? SymbolRenamed;
    private bool _renameIsFunction;

    public ObservableCollection<TabData> Tabs { get; } = [];

    public bool InvertConditionals
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            _sources.Clear();

            if (SelectedTab is not null)
                ShowFunction(SelectedTab.Name);

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(InvertConditionals)));
        }
    }

    public bool TextWrapping
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;

            if (_editor is not null)
                _editor.WordWrap = value;

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TextWrapping)));
        }
    }

    public TabData? SelectedTab
    {
        get;
        set
        {
            if (field == value)
                return;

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
        AddHandler(KeyDownEvent, OnDecompilerKeyDown, RoutingStrategies.Tunnel);
    }

    public void SetDecompiler(Decompiler decompiler)
    {
        _decompiler = decompiler;
        _sources.Clear();
        _stackRenames.Clear();
        _decompiler.StackRenames.Clear();
        ClearTabs();

        var defaultFunction = decompiler.File.FindEntryPoint();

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

    public async void ShowFunction(string name)
    {
        if (_decompiler is not { } decompiler)
            return;

        decompiler.CurrentFunctionName = name;

        if (_sources.TryGetValue(name, out var source))
        {
            OpenTab(name, source);
            return;
        }

        var tab = OpenTab(name, "// Decompiling…");

        try
        {
            await decompiler.DecompileFunctionAsync(name);

            if (!ReferenceEquals(_decompiler, decompiler) || !Tabs.Contains(tab))
                return;

            source = BuildFunctionSource(tab.Name);
            _sources[tab.Name] = source;
            tab.Document.Text = source;
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_decompiler, decompiler) && Tabs.Contains(tab))
                tab.Document.Text = $"/* Failed to decompile {tab.Name}: {error.Message} */";
        }
    }

    public void RefreshFunction(string name)
    {
        if (_decompiler is null)
            return;

        _sources.Remove(name);
        var tab = Tabs.FirstOrDefault(item => item.Name == name);

        if (tab is not null)
        {
            var active = ReferenceEquals(tab, SelectedTab);
            var caret = _editor?.CaretOffset ?? 0;
            var offset = _editor?.TextArea.TextView.ScrollOffset ?? default;
            tab.Document.Text = BuildFunctionSource(name);

            if (active && _editor is not null)
            {
                _editor.CaretOffset = Math.Min(caret, tab.Document.TextLength);
                _editor.ScrollToVerticalOffset(offset.Y);
                _editor.ScrollToHorizontalOffset(offset.X);
            }
        }
    }

    public void RenameFunction(string oldName, string newName)
    {
        CommitPendingRename();

        MoveKey(_stackRenames, oldName, newName);

        if (_decompiler is not null)
        {
            MoveKey(_decompiler.StackRenames, oldName, newName);

            if (_decompiler.CurrentFunctionName == oldName)
                _decompiler.CurrentFunctionName = newName;
        }

        var tab = Tabs.FirstOrDefault(item => item.Name == oldName);

        if (tab is not null)
        {
            tab.Name = newName;
            tab.OnPropertyChanged(nameof(TabData.Name));
        }

        RefreshAllTabs();
    }

    private void RefreshAllTabs()
    {
        _sources.Clear();
        var caret = _editor?.CaretOffset ?? 0;

        foreach (var tab in Tabs)
            tab.Document.Text = BuildFunctionSource(tab.Name);

        if (_editor is not null)
            _editor.CaretOffset = Math.Min(caret, _editor.Document.TextLength);
    }

    private static void MoveKey<T>(IDictionary<string, T> dict, string oldKey, string newKey)
    {
        if (!dict.TryGetValue(oldKey, out var value))
            return;

        dict.Remove(oldKey);
        dict[newKey] = value;
    }

    private string BuildFunctionSource(string name)
    {
        if (_decompiler is null)
            return EmptyText;

        var function = _decompiler.Ast.GetFunctionNode(name);

        if (function is null)
            return $"// No decompiled body found for {name}";

        try
        {
            var builder = new SourceCodeBuilder
            {
                Settings = new SourceCodeBuilderSettings
                {
                    InvertConditionals = InvertConditionals,
                    StackRenames = _decompiler.StackRenames.GetValueOrDefault(name)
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

        _editor?.Text = EmptyText;
    }

    private void CloseTab(TabData tab)
    {
        var index = Tabs.IndexOf(tab);

        if (index < 0)
            return;

        Tabs.RemoveAt(index);

        if (!ReferenceEquals(SelectedTab, tab))
            return;

        if (Tabs.Count > 0)
            SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
        else
        {
            SelectedTab = null;
            _editor?.Text = EmptyText;
        }

        if (_decompiler is not null)
            _decompiler.CurrentFunctionName = SelectedTab?.Name;
    }

    private void OnDecompilerKeyDown(object? sender, KeyEventArgs e)
    {
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        if (e.Key != Key.W || e.KeyModifiers != modifier)
            return;

        e.Handled = true;
        CommitPendingRename();

        if (SelectedTab is { } tab)
        {
            CloseTab(tab);
            _editor?.TextArea.Focus();
        }
    }

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        CommitPendingRename();

        if (sender is not Border { DataContext: TabData tab })
            return;

        if (e is PointerPressedEventArgs pointer
            && pointer.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
        {
            CloseTab(tab);
            e.Handled = true;
            return;
        }

        SelectedTab = tab;
    }

    private void CloseTab_Click(object? sender, RoutedEventArgs e)
    {
        CommitPendingRename();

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
        editor.WordWrap = TextWrapping;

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
        _whitespaceProvider = new SmartWhitespaceSectionProvider();
        editor.TextArea.ReadOnlySectionProvider = _whitespaceProvider;
        editor.TextArea.TextEntering += TextArea_TextEntering;
        editor.TextArea.AddHandler(KeyDownEvent, TextArea_KeyDown, RoutingStrategies.Tunnel);

        ThemeManager.SyntaxThemeChanged -= OnThemeChanged;
        ThemeManager.SyntaxThemeChanged += OnThemeChanged;

        _editorConfigured = true;

        if (SelectedTab is not null)
            editor.Document = SelectedTab.Document;

        DecompilerEditor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        DecompilerEditor.TextArea.TextView.ScrollOffsetChanged += OnEditorScrolled;
    }

    private void OnDecompilerEditorDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _rename?.Cancel();
        DecompilerEditor.RemoveHandler(KeyDownEvent, OnEditorKeyDown);
        DecompilerEditor.TextArea.TextView.ScrollOffsetChanged -= OnEditorScrolled;

        if (_editor == null)
            return;

        _editor.TextArea.TextEntering -= TextArea_TextEntering;
        _editor.TextArea.RemoveHandler(KeyDownEvent, TextArea_KeyDown);

        ThemeManager.SyntaxThemeChanged -= OnThemeChanged;

        _editor = null;
    }

    private void TextArea_TextEntering(object? sender, TextInputEventArgs e)
    {
        if (_editor == null || string.IsNullOrEmpty(e.Text))
            return;

        if (_inlineRenameActive || _rename is not null)
            return;

        // The decompiler is read-only outside an active rename session.
        e.Handled = true;
    }

    private void OnThemeChanged()
    {
        try
        {
            if (_editor == null)
                return;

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
        if (_editor == null)
            return;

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

        if (e.Key is not (Key.Tab or Key.Enter))
            return;

        if (!IsPositionValidForWhitespace(_editor.Document, _editor.CaretOffset))
            e.Handled = true;
    }

    private void RenameFromMenu(object? sender, RoutedEventArgs e)
        => Dispatcher.UIThread.Post(() => BeginRename(), DispatcherPriority.Background);

    private void CopyFromMenu(object? sender, RoutedEventArgs e) => DecompilerEditor.Copy();

    private void SelectAllFromMenu(object? sender, RoutedEventArgs e) => DecompilerEditor.SelectAll();

    public void BeginRename()
    {
        if (_rename is not null || _decompiler is null)
            return;

        var editor = DecompilerEditor;
        var text = editor.Text;
        var offset = editor.SelectionLength > 0 ? editor.SelectionStart : editor.CaretOffset;

        if (CIdentifierScanner.Resolve(text, offset, IsDecompiledFunction) is not { } target)
            return;

        if (!CanRename(target))
        {
            var kind = target.IsFunction ? "function" : "variable";
            Utils.DialogUtils.ShowErrorAsync($"Rename {kind}", $"'{target.Name}' is not a renameable {kind}.");
            return;
        }

        if (target.IsFunction)
        {
            var taken = new HashSet<string>(target.ScopeIdentifiers, StringComparer.Ordinal);
            taken.UnionWith(_decompiler.File.Functions.Select(f => f.Name));
            taken.Remove(target.Name);
            target = target with { ScopeIdentifiers = taken };
        }

        editor.TextArea.Focus();
        _renameIsFunction = target.IsFunction;
        _rename = new InlineRenameSession(editor, target);
        _rename.NameEdited += () => RenamePopup.IsOpen = false;
        _rename.Finished += OnRenameFinished;

        var suggestions = target.IsFunction
            ? RenameSuggestions.ForFunction(target,
                target.Name == SelectedTab?.Name ? text : BuildFunctionSource(target.Name))
            : RenameSuggestions.For(target, text);
        ShowSuggestions(suggestions);
    }

    private bool IsDecompiledFunction(string name) => _decompiler?.GetFunctionNames().Contains(name) == true;

    private bool CanRename(RenameTarget target)
    {
        if (_decompiler is null || SelectedTab is null)
            return false;

        if (target.IsFunction)
            return IsDecompiledFunction(target.Name);

        var name = target.Name;
        var isRenamedStack = _stackRenames.TryGetValue(SelectedTab.Name, out var renames)
                             && renames.Values.Contains(name);

        if (name.StartsWith("stack_", StringComparison.Ordinal) || isRenamedStack)
            return true;

        var function = _decompiler.Ast.GetFunctionNode(SelectedTab.Name);
        return function is not null && SymbolRenamer.IsRenameable(function, name);
    }

    private void PersistRename(string oldName, string newName)
    {
        if (_editor is null || SelectedTab is null || _decompiler is null)
            return;

        var tabName = SelectedTab.Name;

        var isRenamedStack = _stackRenames.TryGetValue(tabName, out var existing)
                             && existing.Values.Contains(oldName);

        if (oldName.StartsWith("stack_", StringComparison.Ordinal) || isRenamedStack)
        {
            if (!_stackRenames.TryGetValue(tabName, out var renames))
                _stackRenames[tabName] = renames = [];

            var original = renames.FirstOrDefault(x => x.Value == oldName).Key;

            if (string.IsNullOrEmpty(original))
                original = oldName;

            renames[original] = newName;

            if (!_decompiler.StackRenames.TryGetValue(tabName, out var shared))
                _decompiler.StackRenames[tabName] = shared = [];

            shared[original] = newName;
        }
        else
        {
            var function = _decompiler.Ast.GetFunctionNode(tabName);

            if (function is null)
            {
                Utils.DialogUtils.ShowErrorAsync("Rename variable", "Function not found.");
            }
            else if (!SymbolRenamer.TryRename(function, oldName, newName, out var renamed, out var error))
            {
                Utils.DialogUtils.ShowErrorAsync("Rename variable", error);
            }
            else
            {
                var index = _decompiler.Ast.RootNodes.IndexOf(function);

                if (index >= 0)
                    _decompiler.Ast.RootNodes[index] = renamed;
            }
        }

        var caret = _editor.CaretOffset;
        _sources.Remove(tabName);
        SelectedTab.Document.Text = BuildFunctionSource(tabName);
        _editor.CaretOffset = Math.Min(caret, SelectedTab.Document.TextLength);
    }

    public void CommitPendingRename() => _rename?.CommitOrCancel();

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_rename is null)
        {
            if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None)
            {
                BeginRename();
                e.Handled = true;
            }

            return;
        }

        // Prevent "InvalidOperationException: No undo group should be open" exception

        if (IsUndoOrRedo(e))
        {
            _rename.Cancel();
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Enter or Key.Tab:
                _rename.TryCommit();
                e.Handled = true;
                break;

            case Key.Escape:

                if (RenamePopup.IsOpen)
                    RenamePopup.IsOpen = false;
                else
                    _rename.Cancel();

                e.Handled = true;
                break;

            case Key.Up or Key.Down when RenamePopup.IsOpen:
                MoveSuggestion(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;
        }
    }

    private static bool IsUndoOrRedo(KeyEventArgs e)
    {
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        if (!e.KeyModifiers.HasFlag(modifier))
            return false;

        return e.Key == Key.Z || (e.Key == Key.Y && !OperatingSystem.IsMacOS());
    }

    private void ShowSuggestions(IReadOnlyList<string> items)
    {
        SuggestionsList.ItemsSource = items;
        SuggestionsList.SelectedIndex = -1;

        if (items.Count == 0 || _rename is null)
            return;

        var textView = DecompilerEditor.TextArea.TextView;
        var location = DecompilerEditor.Document.GetLocation(_rename.PrimaryStart);
        var pos = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineBottom)
                  - textView.ScrollOffset;

        RenamePopup.PlacementTarget = textView;
        RenamePopup.PlacementRect = new Rect(pos.X, pos.Y, 1, 1);
        RenamePopup.IsOpen = true;
    }

    private void MoveSuggestion(int delta)
    {
        var count = SuggestionsList.ItemCount;

        if (count == 0)
            return;

        var i = SuggestionsList.SelectedIndex;
        SuggestionsList.SelectedIndex = i < 0 ? (delta > 0 ? 0 : count - 1) : (i + delta + count) % count;
        SuggestionsList.ScrollIntoView(SuggestionsList.SelectedIndex);
    }

    private void SuggestionsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_rename is not null && SuggestionsList.SelectedItem is string name)
            _rename.ApplySuggestion(name);
    }

    private void SuggestionsList_Tapped(object? sender, TappedEventArgs e)
    {
        if (SuggestionsList.SelectedItem is string)
            _rename?.TryCommit();
    }

    private void OnEditorScrolled(object? sender, EventArgs e) => RenamePopup.IsOpen = false;

    private void OnRenameFinished(RenameResult result)
    {
        RenamePopup.IsOpen = false;
        _rename = null;
        var isFunction = _renameIsFunction;

        if (!result.Committed || result.OldName == result.NewName)
            return;

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (isFunction)
                PersistFunctionRename(result.OldName, result.NewName);
            else
                PersistRename(result.OldName, result.NewName);

            SymbolRenamed?.Invoke(this, result);
        });
    }

    private void PersistFunctionRename(string oldName, string newName)
    {
        if (_decompiler is null)
            return;

        if (!_decompiler.RenameFunction(oldName, newName, out var error))
        {
            Utils.DialogUtils.ShowErrorAsync("Rename function", error);
            RefreshAllTabs();
            return;
        }

        RevZTools.NotifyFunctionRenamed(oldName, newName);
    }

    private void BeginInlineRename()
    {
        if (_editor is null || SelectedTab is null || _decompiler is null)
            return;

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
                             && stackRenames.ContainsValue(name);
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
        if (_editor is null || !_inlineRenameActive)
            return;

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

        if (_editor is null)
            return;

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

        RevZTools.NotifyFunctionRenamed(oldName, newName);
    }

    private void ApplyRename(string oldName, string newName, int offset)
    {
        if (_editor is null || SelectedTab is null || _decompiler is null)
            return;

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

            if (string.IsNullOrEmpty(original))
                original = oldName;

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

            if (index >= 0)
                _decompiler.Ast.RootNodes[index] = renamed;
        }

        _sources.Remove(SelectedTab.Name);
        var result = BuildFunctionSource(SelectedTab.Name);
        SelectedTab.Document.Text = result;
        _editor.CaretOffset = Math.Min(offset, result.Length);
    }

    private static bool TryGetIdentifier(string text, int offset, out string identifier)
    {
        identifier = string.Empty;

        if (text.Length == 0)
            return false;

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
                while (i < text.Length && IsIdentifierPart(text[i]))
                    i++;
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
            if (!IsIdentifierPart(text[i]))
            {
                i++;
                continue;
            }

            var start = i++;
            while (i < text.Length && IsIdentifierPart(text[i]))
                i++;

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
    private static IBrush TabActiveBg => UiBrushes.Get("Third");
    private static IBrush TabInactiveBg => UiBrushes.Get("TabInactiveBg");

    public string Name { get; set; } = name;
    public TextDocument Document { get; set; } = document;

    public bool IsSelected
    {
        get;
        set
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Background)));
        }
    }

    public IBrush Background => IsSelected ? TabActiveBg : TabInactiveBg;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void OnPropertyChanged(string propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public class SmartWhitespaceSectionProvider : IReadOnlySectionProvider
{
    public bool AllowRename { get; set; }

    // Do not allow edits in the decompiled source unless rename is active.

    public bool CanInsert(int offset) => AllowRename;

    public IEnumerable<ISegment> GetDeletableSegments(ISegment segment)
    {
        if (AllowRename)
            yield return new AllowedSegment(segment.Offset, segment.Length);

        // No deletions are allowed outside rename either (including whitespace).
    }
}

public class AllowedSegment(int offset, int length) : ISegment
{
    public int Offset { get; } = offset;
    public int Length { get; } = length;
    public int EndOffset => Offset + Length;
}
