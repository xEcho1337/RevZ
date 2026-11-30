using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using RevZ.Theme;

namespace RevZ.Views.Panels;

public partial class ThemeCardSelector : OptionSelector
{
    public static readonly StyledProperty<bool> UseSyntaxPreviewProperty =
        AvaloniaProperty.Register<ThemeCardSelector, bool>(nameof(UseSyntaxPreview));

    /// <summary>Raised when the "Upload your own" card is clicked.</summary>
    public static readonly RoutedEvent<RoutedEventArgs> UploadRequestedEvent =
        RoutedEvent.Register<ThemeCardSelector, RoutedEventArgs>(nameof(UploadRequested), RoutingStrategies.Bubble);

    private IReadOnlyList<object> _items = [];

    public ThemeCardSelector()
    {
        InitializeComponent();
    }

    public bool UseSyntaxPreview
    {
        get => GetValue(UseSyntaxPreviewProperty);
        set => SetValue(UseSyntaxPreviewProperty, value);
    }

    public event EventHandler<RoutedEventArgs>? UploadRequested
    {
        add => AddHandler(UploadRequestedEvent, value);
        remove => RemoveHandler(UploadRequestedEvent, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ItemsSourceProperty || change.Property == UseSyntaxPreviewProperty)
            RebuildCards();
        else if (change.Property == SelectedItemProperty)
            UpdateSelection();
    }

    private void RebuildCards()
    {
        // Always build a fresh list: mutating the instance the ItemsControl is
        // already showing (List<T> has no change notifications) leaves it stale.
        var items = new List<object>();
        if (ItemsSource is not null)
        {
            foreach (var item in ItemsSource)
            {
                if (item is not ThemeDefinition theme)
                    continue;

                items.Add(UseSyntaxPreview
                    ? new SyntaxThemeCardItem(theme)
                    : new UiThemeCardItem(theme));
            }
        }

        // Always last.
        items.Add(new UploadThemeCardItem(UseSyntaxPreview ? 60 : 52));

        _items = items;
        CardsControl.ItemsSource = items;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        // Compare by id: reloading themes after an import creates new instances.
        var selectedId = (SelectedItem as ThemeDefinition)?.Id;
        foreach (var item in _items.OfType<ThemeCardItem>())
            item.IsSelected = selectedId is not null && item.Theme.Id == selectedId;
    }

    private void Card_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ThemeCardItem item })
            SelectedItem = item.Theme;
    }

    private void Upload_OnClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RaiseEvent(new RoutedEventArgs(UploadRequestedEvent));
    }
}

/// <summary>Placeholder card that opens the theme import flow.</summary>
public sealed class UploadThemeCardItem(double previewHeight)
{
    public double PreviewHeight { get; } = previewHeight;
}

public abstract class ThemeCardItem : INotifyPropertyChanged
{
    private bool _isSelected;

    protected ThemeCardItem(ThemeDefinition theme)
    {
        Theme = theme;
        CardBackground = Brush.Parse(theme.Colors.Surface);
        NormalBorder = Brush.Parse(theme.Colors.Border);
        Accent = Brush.Parse(theme.Colors.Accent);
        Label = Brush.Parse(theme.Colors.TextPrimary);
    }

    public ThemeDefinition Theme { get; }
    public string Name => Theme.Name;
    public IBrush CardBackground { get; }
    public IBrush NormalBorder { get; }
    public IBrush Accent { get; }
    public IBrush Label { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BorderBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BorderThickness)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ContentPadding)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckVisible)));
        }
    }

    public IBrush BorderBrush => IsSelected ? Accent : NormalBorder;
    public Thickness BorderThickness => IsSelected ? new Thickness(2) : new Thickness(1);
    public Thickness ContentPadding => IsSelected ? new Thickness(7) : new Thickness(8);
    public bool CheckVisible => IsSelected;

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class UiThemeCardItem : ThemeCardItem
{
    public UiThemeCardItem(ThemeDefinition theme)
        : base(theme)
    {
        var colors = theme.Colors;
        PreviewBackground = Brush.Parse(colors.Background);
        PreviewSidebar = Brush.Parse(colors.Surface);
        PreviewBorder = Brush.Parse(colors.Border);
        PreviewText = Brush.Parse(colors.TextPrimary);
        PreviewMuted = Brush.Parse(colors.TextMuted);
    }

    public IBrush PreviewBackground { get; }
    public IBrush PreviewSidebar { get; }

    /// <summary>
    /// Theme border color, used in the preview for the outline, the sidebar
    /// divider and the top bar separator. It stays visible even when the card
    /// is selected and its own border switches to the accent.
    /// </summary>
    public IBrush PreviewBorder { get; }

    public IBrush PreviewText { get; }
    public IBrush PreviewMuted { get; }
}

public sealed class SyntaxThemeCardItem : ThemeCardItem
{
    public SyntaxThemeCardItem(ThemeDefinition theme)
        : base(theme)
    {
        var colors = theme.Colors;
        var syntax = theme.Syntax;
        PreviewBackground = Brush.Parse(colors.Background);
        TextBrush = Brush.Parse(syntax.Default);
        KeywordBrush = Brush.Parse(syntax.Keywords);
        TypeBrush = Brush.Parse(syntax.Types);
        FunctionBrush = Brush.Parse(syntax.FunctionCalls);
        StringBrush = Brush.Parse(syntax.Strings);
        CommentBrush = Brush.Parse(syntax.Comments);
        NumberBrush = Brush.Parse(syntax.Numbers);
        VariableBrush = Brush.Parse(syntax.Variables);
    }

    public IBrush PreviewBackground { get; }
    public IBrush TextBrush { get; }
    public IBrush KeywordBrush { get; }
    public IBrush TypeBrush { get; }
    public IBrush FunctionBrush { get; }
    public IBrush StringBrush { get; }
    public IBrush CommentBrush { get; }
    public IBrush NumberBrush { get; }
    public IBrush VariableBrush { get; }
}