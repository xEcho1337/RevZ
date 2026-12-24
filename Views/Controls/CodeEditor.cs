using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using RevZ.Theme;

namespace RevZ.Views.Controls;

public sealed class CodeEditEventArgs(int offset, int length, string text) : EventArgs
{
    public int Offset { get; } = offset;
    public int Length { get; } = length;
    public string Text { get; } = text;
}

public readonly record struct CodeHighlight(int Offset, int Length, bool IsPrimary, bool IsValid);

/// <summary>Code selection, navigation and controlled symbol editing, using Avalonia's text input primitives.</summary>
public sealed class CodeEditor : TextBox
{
    public static readonly StyledProperty<bool> ShowLineNumbersProperty =
        AvaloniaProperty.Register<CodeEditor, bool>(nameof(ShowLineNumbers), true);
    public static readonly StyledProperty<Thickness> LineNumbersMarginProperty =
        AvaloniaProperty.Register<CodeEditor, Thickness>(nameof(LineNumbersMargin), new Thickness(20, 0));

    private CodeDocument _document = new();
    private bool _updatingText;
    private CodeGutter? _gutter;
    private CodeDecorationLayer? _decorations;
    private CodeTextLayer? _textLayer;
    private ScrollViewer? _scroll;
    private IReadOnlyList<CodeHighlight> _highlights = [];

    public CodeTextPresenter? Presenter { get; private set; }
    public event EventHandler? CaretOffsetChanged;
    public event EventHandler? DocumentChanging;
    public event EventHandler? ScrollOffsetChanged;
    public event EventHandler<CodeEditEventArgs>? EditRequested;

    public CodeEditor()
    {
        AcceptsReturn = true;
        IsReadOnly = true;
        IsUndoEnabled = false;
        DragDrop.SetAllowDrop(this, false);
        _document.TextChanged += OnDocumentChanged;
    }

    public bool ShowLineNumbers
    {
        get => GetValue(ShowLineNumbersProperty);
        set => SetValue(ShowLineNumbersProperty, value);
    }

    public Thickness LineNumbersMargin
    {
        get => GetValue(LineNumbersMarginProperty);
        set => SetValue(LineNumbersMarginProperty, value);
    }

    public bool WordWrap
    {
        get => TextWrapping != TextWrapping.NoWrap;
        set => TextWrapping = value ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    public ScrollBarVisibility HorizontalScrollBarVisibility
    {
        get => ScrollViewer.GetHorizontalScrollBarVisibility(this);
        set => ScrollViewer.SetHorizontalScrollBarVisibility(this, value);
    }

    public ScrollBarVisibility VerticalScrollBarVisibility
    {
        get => ScrollViewer.GetVerticalScrollBarVisibility(this);
        set => ScrollViewer.SetVerticalScrollBarVisibility(this, value);
    }

    public CodeDocument Document
    {
        get => _document;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(value, _document))
                return;
            DocumentChanging?.Invoke(this, EventArgs.Empty);
            _document.TextChanged -= OnDocumentChanged;
            _document = value;
            _document.TextChanged += OnDocumentChanged;
            OnDocumentChanged(this, EventArgs.Empty);
            Select(0, 0);
            if (_scroll != null)
                _scroll.Offset = default;
        }
    }

    public int CaretOffset
    {
        get => CaretIndex;
        set => CaretIndex = Math.Clamp(value, 0, Document.TextLength);
    }

    public int SelectionLength => Math.Abs(SelectionEnd - SelectionStart);
    public Vector ScrollOffset => _scroll?.Offset ?? default;
    public Size Viewport => _scroll?.Viewport ?? Bounds.Size;
    internal bool IsRefreshingSource => _updatingText;

    public IReadOnlyList<CodeHighlight> Highlights
    {
        get => _highlights;
        set
        {
            _highlights = value;
            _decorations?.InvalidateVisual();
        }
    }

    public void Select(int offset, int length)
    {
        offset = Math.Clamp(offset, 0, Document.TextLength);
        var end = Math.Clamp(offset + length, 0, Document.TextLength);
        CaretIndex = end;
        SelectionStart = offset;
        SelectionEnd = end;
    }

    public void ScrollToVerticalOffset(double offset)
    {
        if (_scroll != null)
            _scroll.Offset = _scroll.Offset.WithY(offset);
    }

    public void ScrollToHorizontalOffset(double offset)
    {
        if (_scroll != null)
            _scroll.Offset = _scroll.Offset.WithX(offset);
    }

    public Point GetPosition(int offset)
    {
        if (Presenter is not { } presenter)
            return default;
        var rect = presenter.TextLayout.HitTestTextPosition(Math.Clamp(offset, 0, Document.TextLength));
        return presenter.TranslatePoint(rect.BottomLeft, this) ?? default;
    }

    public void RefreshSyntax()
    {
        Presenter?.RefreshSyntax();
        _gutter?.InvalidateVisual();
        _decorations?.InvalidateVisual();
        _textLayer?.Refresh();
    }

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        _updatingText = true;
        try
        {
            SetCurrentValue(TextProperty, _document.Text);
        }
        finally
        {
            _updatingText = false;
        }
        _gutter?.InvalidateMeasure();
        _gutter?.InvalidateVisual();
        _decorations?.InvalidateVisual();
        _textLayer?.Refresh();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_scroll != null)
            _scroll.ScrollChanged -= OnScrollChanged;
        if (Presenter != null)
            Presenter.PropertyChanged -= OnPresenterChanged;
        base.OnApplyTemplate(e);
        Presenter = e.NameScope.Find<CodeTextPresenter>("PART_TextPresenter");
        if (Presenter != null)
            Presenter.PropertyChanged += OnPresenterChanged;
        _gutter = e.NameScope.Find<CodeGutter>("PART_Gutter");
        _decorations = e.NameScope.Find<CodeDecorationLayer>("PART_Decorations");
        _textLayer = e.NameScope.Find<CodeTextLayer>("PART_TextLayer");
        _scroll = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
        if (_gutter != null)
            _gutter.Editor = this;
        if (_decorations != null)
            _decorations.Editor = this;
        if (_textLayer != null)
            _textLayer.Editor = this;
        if (_scroll != null)
            _scroll.ScrollChanged += OnScrollChanged;
    }

    private void OnPresenterChanged(object? sender, AvaloniaPropertyChangedEventArgs e) => _textLayer?.Refresh();

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (Presenter is { } presenter)
        {
            var tail = Math.Max(0, Math.Min(Viewport.Height, presenter.TextLayout.Height) - LineHeight);
            var margin = new Thickness(0, 0, 0, tail);
            if (presenter.Margin != margin)
                presenter.Margin = margin;
        }
        _gutter?.InvalidateVisual();
        _decorations?.InvalidateVisual();
        _textLayer?.Refresh();
        ScrollOffsetChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == TextProperty && !_updatingText)
            _document.Text = Text ?? string.Empty;
        base.OnPropertyChanged(change);
        if (change.Property == CaretIndexProperty)
            CaretOffsetChanged?.Invoke(this, EventArgs.Empty);
        if (change.Property == CaretIndexProperty || change.Property == SelectionStartProperty
            || change.Property == SelectionEndProperty || change.Property == IsFocusedProperty)
            _textLayer?.Refresh(resetCaret: true);
        if (change.Property == FontSizeProperty || change.Property == FontFamilyProperty
            || change.Property == ShowLineNumbersProperty || change.Property == LineNumbersMarginProperty
            || change.Property == TextWrappingProperty)
        {
            if (change.Property == FontSizeProperty || change.Property == FontFamilyProperty)
                UpdateLineHeight();
            _gutter?.InvalidateMeasure();
            _gutter?.InvalidateVisual();
            _decorations?.InvalidateVisual();
            _textLayer?.Refresh();
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (!e.Handled && !IsReadOnly && e.Text is { Length: > 0 } text)
            RequestEdit(Math.Min(SelectionStart, SelectionEnd), SelectionLength, text);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Handled)
            return;
        if (e.Key is Key.PageUp or Key.PageDown && Presenter is { } presenter
            && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None)
        {
            var anchor = SelectionStart;
            var rect = presenter.TextLayout.HitTestTextPosition(CaretIndex);
            var direction = e.Key == Key.PageDown ? 1 : -1;
            var distance = Math.Max(LineHeight, Viewport.Height - LineHeight);
            presenter.MoveCaretToPoint(new Point(rect.Left, rect.Top + direction * distance + LineHeight / 2));
            CaretIndex = presenter.CaretIndex;
            SelectionStart = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? anchor : CaretIndex;
            SelectionEnd = CaretIndex;
            e.Handled = true;
            return;
        }
        var hotkeys = Application.Current!.PlatformSettings!.HotkeyConfiguration;
        var paste = hotkeys.Paste.Exists(gesture => gesture.Matches(e));
        var cut = hotkeys.Cut.Exists(gesture => gesture.Matches(e));
        if (paste || cut)
        {
            if (!IsReadOnly)
            {
                if (paste)
                    Paste();
                else
                {
                    Copy();
                    RequestEdit(Math.Min(SelectionStart, SelectionEnd), SelectionLength, "");
                }
            }
            e.Handled = true;
            return;
        }

        if (!IsReadOnly && e.Key is Key.Back or Key.Delete)
        {
            var start = Math.Min(SelectionStart, SelectionEnd);
            var length = SelectionLength;
            if (length == 0)
            {
                var wordModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Alt : KeyModifiers.Control;
                var end = start;
                if (e.Key == Key.Back && start > 0)
                {
                    start--;
                    if (e.KeyModifiers.HasFlag(wordModifier))
                        while (start > 0 && IsIdentifierPart(Document.Text[start - 1])) start--;
                }
                else if (e.Key == Key.Delete && end < Document.TextLength)
                {
                    end++;
                    if (e.KeyModifiers.HasFlag(wordModifier))
                        while (end < Document.TextLength && IsIdentifierPart(Document.Text[end])) end++;
                }
                length = end - start;
            }
            if (length > 0)
                RequestEdit(start, length, "");
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    public new async void Paste()
    {
        if (IsReadOnly || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        var document = Document;
        var start = Math.Min(SelectionStart, SelectionEnd);
        var length = SelectionLength;
        var handler = EditRequested;
        var text = await clipboard.TryGetTextAsync();
        if (!IsReadOnly && ReferenceEquals(Document, document) && handler == EditRequested
            && start == Math.Min(SelectionStart, SelectionEnd) && length == SelectionLength && text != null)
            RequestEdit(start, length, text);
    }

    private void RequestEdit(int offset, int length, string text) =>
        EditRequested?.Invoke(this, new CodeEditEventArgs(offset, length, text));

    private static bool IsIdentifierPart(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateLineHeight();
        ThemeManager.SyntaxThemeChanged += RefreshSyntax;
        ThemeManager.UiThemeChanged += RefreshSyntax;
    }

    private void UpdateLineHeight()
    {
        var metrics = new FormattedText("x", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground);
        // Preserve the line spacing used by the existing source views.
        LineHeight = metrics.Height * 1.16;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ThemeManager.SyntaxThemeChanged -= RefreshSyntax;
        ThemeManager.UiThemeChanged -= RefreshSyntax;
        base.OnDetachedFromVisualTree(e);
    }
}
