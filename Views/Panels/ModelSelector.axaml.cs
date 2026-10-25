using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Revbro.Views.Panels;

public sealed record ModelOption(string Value, string DisplayText, string IconPath);

public partial class ModelSelector : UserControl
{
    private bool _isRefreshing;
    private INotifyCollectionChanged? _itemsSubscription;

    private static readonly Dictionary<string, string> ProviderIcons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["opencode"] = "/Assets/Icons/providers/opencode.svg",
        ["deepseek"] = "/Assets/Icons/providers/deepseek.svg",
        ["openai"] = "/Assets/Icons/providers/openai.svg",
        ["anthropic"] = "/Assets/Icons/providers/anthropic.svg",
        ["google"] = "/Assets/Icons/providers/google.svg",
        ["meta"] = "/Assets/Icons/providers/meta.svg",
        ["mistral"] = "/Assets/Icons/providers/mistral.svg",
        ["xai"] = "/Assets/Icons/providers/xai.svg",
        ["qwen"] = "/Assets/Icons/providers/qwen.svg"
    };
    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<ModelSelector, IEnumerable?>(nameof(ItemsSource));
    public static readonly StyledProperty<object?> SelectedItemProperty =
        AvaloniaProperty.Register<ModelSelector, object?>(nameof(SelectedItem), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public object? SelectedItem
    {
        get => GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    public ModelSelector()
    {
        InitializeComponent();
        ModelPopup.PlacementTarget = SelectorButton;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ItemsSourceProperty)
            return;

        if (_itemsSubscription is not null)
            _itemsSubscription.CollectionChanged -= ItemsSourceChanged;
        _itemsSubscription = change.NewValue as INotifyCollectionChanged;
        if (_itemsSubscription is not null)
            _itemsSubscription.CollectionChanged += ItemsSourceChanged;
        if (ModelPopup?.IsOpen == true)
            RefreshModels();
    }

    private void ItemsSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (ModelPopup?.IsOpen == true)
            Dispatcher.UIThread.Post(RefreshModels);
    }

    private void TogglePopup(object? sender, RoutedEventArgs e)
    {
        ModelPopup.IsOpen = !ModelPopup.IsOpen;
        if (ModelPopup.IsOpen)
        {
            UpdateButtonText();
            RefreshModels();
            Dispatcher.UIThread.Post(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }, DispatcherPriority.Input);
        }
    }

    private void UpdateButtonText()
    {
        var selectedText = SelectedItem?.ToString() ?? "Choose a model";
        var separator = selectedText.IndexOf('/');
        var modelText = separator >= 0 ? selectedText[(separator + 1)..] : selectedText;
        SelectedModelText.Text = modelText;
    }

    private void FilterModels(object? sender, TextChangedEventArgs e) => RefreshModels();

    private void RefreshModels()
    {
        var query = SearchBox?.Text?.Trim() ?? string.Empty;
        var models = (ItemsSource ?? Enumerable.Empty<object>()).Cast<object>().ToArray();
        var longestModelWidth = models.Length == 0
            ? 100
            : models.Max(model => GetModelDisplayName(model.ToString() ?? string.Empty).Length) * 7 + 58;
        ModelPopup.Width = Math.Max(180, longestModelWidth);
        _isRefreshing = true;
        try
        {
            ModelList.SelectedItem = null;
            ModelList.ItemsSource = models
                .Where(model => string.IsNullOrWhiteSpace(query) || model.ToString()!.Contains(query, System.StringComparison.OrdinalIgnoreCase))
                .Select(model =>
                {
                    var value = model.ToString()!;
                    var separator = value.IndexOf('/');
                    var provider = separator >= 0 ? value[..separator] : string.Empty;
                    return new ModelOption(value, GetModelDisplayName(value), GetIconPath(provider));
                })
                .OrderBy(x => x.DisplayText)
                .ToArray();
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void SelectModel(object? sender, SelectionChangedEventArgs e)
    {
        if (_isRefreshing) return;
        if (ModelList.SelectedItem is null) return;
        SelectedItem = ((ModelOption)ModelList.SelectedItem).Value;
        UpdateButtonText();
        ModelPopup.IsOpen = false;
    }

    private static string GetIconPath(string provider) =>
        ProviderIcons.TryGetValue(provider, out var path)
            ? path
            : "/Assets/Icons/google/ai.svg";

    private static string GetModelDisplayName(string value)
    {
        var separator = value.IndexOf('/');
        return separator >= 0 ? value[(separator + 1)..] : value;
    }
}
