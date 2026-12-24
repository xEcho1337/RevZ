using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RevZ.Views.Controls;

namespace RevZ.Rename;

public sealed record RenameResult(bool Committed, string OldName, string NewName);

/// <summary>Edits one symbol and mirrors it to its occurrences without allowing source edits.</summary>
public sealed class InlineRenameSession
{
    private readonly CodeEditor _editor;
    private readonly CodeDocument _document;
    private readonly string _originalSource;
    private readonly int[] _offsets;
    private readonly int _primaryIndex;
    private readonly IReadOnlySet<string> _scopeIdentifiers;
    private readonly bool _wasReadOnly;
    private bool _updating;
    private bool _finished;

    public string OriginalName { get; }
    public string CurrentName { get; private set; }
    public int PrimaryStart => _offsets[_primaryIndex] + _primaryIndex * (CurrentName.Length - OriginalName.Length);
    public int PrimaryEnd => PrimaryStart + CurrentName.Length;
    public bool IsValid => CIdentifierScanner.IsValidIdentifier(CurrentName)
                           && (CurrentName == OriginalName || !_scopeIdentifiers.Contains(CurrentName));
    public event Action? NameEdited;
    public event Action<RenameResult>? Finished;

    public InlineRenameSession(CodeEditor editor, RenameTarget target)
    {
        _editor = editor;
        _document = editor.Document;
        _originalSource = _document.Text;
        _offsets = target.Occurrences.Select(occurrence => occurrence.Offset).Order().ToArray();
        _primaryIndex = Array.IndexOf(_offsets, target.Primary.Offset);
        _scopeIdentifiers = target.ScopeIdentifiers;
        OriginalName = CurrentName = target.Name;
        _wasReadOnly = editor.IsReadOnly;
        editor.IsReadOnly = false;
        editor.Select(PrimaryStart, CurrentName.Length);
        editor.EditRequested += OnEditRequested;
        editor.CaretOffsetChanged += OnCaretMoved;
        editor.DocumentChanging += OnDocumentChanging;
        editor.LostFocus += OnLostFocus;
        _document.TextChanged += OnSourceChanged;
        UpdateHighlights();
    }

    public void ApplySuggestion(string name)
    {
        if (!_finished && name.All(IsIdentifierPart))
            SetName(name, name.Length);
    }

    private void OnEditRequested(object? sender, CodeEditEventArgs e)
    {
        if (_finished || e.Offset < PrimaryStart || e.Offset + e.Length > PrimaryEnd
            || !e.Text.All(IsIdentifierPart))
            return;
        var start = e.Offset - PrimaryStart;
        var name = CurrentName.Remove(start, e.Length).Insert(start, e.Text);
        SetName(name, start + e.Text.Length);
        NameEdited?.Invoke();
    }

    private void SetName(string name, int caret)
    {
        _updating = true;
        try
        {
            CurrentName = name;
            var builder = new StringBuilder(_originalSource.Length);
            var previous = 0;
            foreach (var offset in _offsets)
            {
                builder.Append(_originalSource, previous, offset - previous);
                builder.Append(name);
                previous = offset + OriginalName.Length;
            }
            builder.Append(_originalSource, previous, _originalSource.Length - previous);
            _document.Text = builder.ToString();
            _editor.Select(PrimaryStart + caret, 0);
            UpdateHighlights();
        }
        finally
        {
            _updating = false;
        }
    }

    public bool TryCommit()
    {
        if (_finished)
            return true;
        if (!IsValid)
        {
            UpdateHighlights();
            return false;
        }
        Finish(true);
        return true;
    }

    public void Cancel()
    {
        if (!_finished)
            Finish(false);
    }

    public void CommitOrCancel()
    {
        if (!TryCommit())
            Cancel();
    }

    private void OnCaretMoved(object? sender, EventArgs e)
    {
        if (!_updating && !_finished && !_editor.IsRefreshingSource
            && (_editor.CaretOffset < PrimaryStart || _editor.CaretOffset > PrimaryEnd))
            CommitOrCancel();
    }

    private void OnDocumentChanging(object? sender, EventArgs e) => Cancel();

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        if (!_updating && !_finished)
            Finish(false, restoreSource: false);
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (!_finished && !_editor.IsKeyboardFocusWithin)
            CommitOrCancel();
    }, DispatcherPriority.Background);

    private void UpdateHighlights() => _editor.Highlights = _offsets.Select((offset, index) =>
        new CodeHighlight(offset + index * (CurrentName.Length - OriginalName.Length), CurrentName.Length,
            index == _primaryIndex, IsValid)).ToArray();

    private void Finish(bool committed, bool restoreSource = true)
    {
        _finished = true;
        _editor.EditRequested -= OnEditRequested;
        _editor.CaretOffsetChanged -= OnCaretMoved;
        _editor.DocumentChanging -= OnDocumentChanging;
        _editor.LostFocus -= OnLostFocus;
        _document.TextChanged -= OnSourceChanged;
        _editor.IsReadOnly = _wasReadOnly;
        _editor.Highlights = [];
        if (!committed && restoreSource)
            _document.Text = _originalSource;
        _editor.Select(_editor.CaretOffset, 0);
        Finished?.Invoke(new RenameResult(committed, OriginalName, committed ? CurrentName : OriginalName));
    }

    private static bool IsIdentifierPart(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}
