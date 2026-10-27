using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using RevZ.Theme;

namespace RevZ.Rename;

public sealed record RenameResult(bool Committed, string OldName, string NewName);

public sealed class InlineRenameSession : IReadOnlySectionProvider, IBackgroundRenderer
{
    private readonly TextArea _area;
    private readonly TextDocument _doc;
    private readonly IReadOnlySectionProvider _previousProvider;
    private readonly List<(TextAnchor Start, TextAnchor End)> _occurrences = [];
    private readonly int _primaryIndex;
    private readonly IReadOnlySet<string> _scopeIdentifiers;
    private bool _syncing, _applyingSuggestion, _changed, _finished;

    public string OriginalName { get; }
    public int PrimaryStart => _occurrences[_primaryIndex].Start.Offset;
    public int PrimaryEnd => _occurrences[_primaryIndex].End.Offset;
    public string CurrentName => _doc.GetText(PrimaryStart, PrimaryEnd - PrimaryStart);

    public bool IsValid
    {
        get
        {
            var name = CurrentName;
            return CIdentifierScanner.IsValidIdentifier(name)
                   && (name == OriginalName || !_scopeIdentifiers.Contains(name));
        }
    }

    public event Action? NameEdited;
    public event Action<RenameResult>? Finished;

    public InlineRenameSession(TextEditor editor, RenameTarget target)
    {
        _area = editor.TextArea;
        _doc = editor.Document;
        _scopeIdentifiers = target.ScopeIdentifiers;
        OriginalName = target.Name;

        foreach (var occ in target.Occurrences)
        {
            if (occ.Offset == target.Primary.Offset)
                _primaryIndex = _occurrences.Count;
            _occurrences.Add((Anchor(occ.Offset, AnchorMovementType.BeforeInsertion),
                              Anchor(occ.End, AnchorMovementType.AfterInsertion)));
        }

        _doc.UndoStack.StartUndoGroup();
        _previousProvider = _area.ReadOnlySectionProvider;
        _area.ReadOnlySectionProvider = this;
        _area.TextView.BackgroundRenderers.Add(this);

        editor.Select(PrimaryStart, PrimaryEnd - PrimaryStart);

        _doc.TextChanged += OnTextChanged;
        _area.Caret.PositionChanged += OnCaretPositionChanged;
        _area.TextEntering += OnTextEntering;
        _area.LostFocus += OnLostFocus;
        _area.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    private TextAnchor Anchor(int offset, AnchorMovementType movement)
    {
        var anchor = _doc.CreateAnchor(offset);
        anchor.MovementType = movement;
        anchor.SurviveDeletion = true;
        return anchor;
    }
    
    public void ApplySuggestion(string name)
    {
        if (_finished) return;
        _applyingSuggestion = true;
        try
        {
            _area.ClearSelection();
            _doc.Replace(PrimaryStart, PrimaryEnd - PrimaryStart, name);
        }
        finally { _applyingSuggestion = false; }
        _area.Caret.Offset = PrimaryEnd;
    }

    public bool TryCommit()
    {
        if (_finished) return true;
        if (!IsValid)
        {
            _area.TextView.InvalidateLayer(KnownLayer.Selection);
            return false;
        }
        Finish(committed: true);
        return true;
    }

    public void Cancel()
    {
        if (!_finished) Finish(committed: false);
    }

    public void CommitOrCancel()
    {
        if (!TryCommit()) Cancel();
    }
    
    private void OnTextChanged(object? sender, EventArgs e)
    {
        if (_syncing || _finished) return;

        var name = CurrentName;
        _syncing = true;
        try
        {
            using (_doc.RunUpdate())
            {
                for (var i = _occurrences.Count - 1; i >= 0; i--)
                {
                    if (i == _primaryIndex) continue;
                    var (start, end) = _occurrences[i];
                    var length = end.Offset - start.Offset;
                    if (length != name.Length || _doc.GetText(start.Offset, length) != name)
                        _doc.Replace(start.Offset, length, name);
                }
            }
        }
        finally { _syncing = false; }

        _changed = true;
        _area.TextView.InvalidateLayer(KnownLayer.Selection);
        if (!_applyingSuggestion)
            NameEdited?.Invoke();
    }

    private void OnCaretPositionChanged(object? sender, EventArgs e)
    {
        if (_syncing || _finished) return;
        var offset = _area.Caret.Offset;
        if (offset < PrimaryStart || offset > PrimaryEnd)
            CommitOrCancel();
    }

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        if (e.Text is { } t && !t.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            e.Handled = true; // no spaces/symbols inside identifier name
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_finished && !_area.IsKeyboardFocusWithin)
                CommitOrCancel();
        }, DispatcherPriority.Background);
    }

    private void Finish(bool committed)
    {
        _finished = true;
        var newName = CurrentName;

        _doc.TextChanged -= OnTextChanged;
        _area.Caret.PositionChanged -= OnCaretPositionChanged;
        _area.TextEntering -= OnTextEntering;
        _area.LostFocus -= OnLostFocus;
        _area.ReadOnlySectionProvider = _previousProvider;
        _area.TextView.BackgroundRenderers.Remove(this);

        _doc.UndoStack.EndUndoGroup();
        if (_changed && (!committed || newName == OriginalName))
        {
            _doc.UndoStack.Undo(); 
            _doc.UndoStack.ClearRedoStack();
        }

        _area.ClearSelection();
        _area.TextView.InvalidateLayer(KnownLayer.Selection);
        Finished?.Invoke(new RenameResult(committed, OriginalName, committed ? newName : OriginalName));
    }
    
    bool IReadOnlySectionProvider.CanInsert(int offset) => offset >= PrimaryStart && offset <= PrimaryEnd;

    IEnumerable<ISegment> IReadOnlySectionProvider.GetDeletableSegments(ISegment segment)
    {
        var start = Math.Max(segment.Offset, PrimaryStart);
        var end = Math.Min(segment.EndOffset, PrimaryEnd);
        return end > start ? [new TextSegment { StartOffset = start, EndOffset = end }] : [];
    }
    
    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_finished) return;

        var primaryPen = new Pen(UiBrushes.Get(IsValid ? "Accent" : "Danger"), 1);
        var otherPen = new Pen(UiBrushes.Get("BorderSubtle"), 1);
        var otherFill = UiBrushes.Get("HighlightSubtle");

        for (var i = 0; i < _occurrences.Count; i++)
        {
            var (start, end) = _occurrences[i];
            var builder = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 3 };
            builder.AddSegment(textView, new TextSegment { StartOffset = start.Offset, EndOffset = end.Offset });
            if (builder.CreateGeometry() is not { } geometry) continue;

            var isPrimary = i == _primaryIndex;
            drawingContext.DrawGeometry(isPrimary ? null : otherFill, isPrimary ? primaryPen : otherPen, geometry);
        }
    }
}