using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace RevZ.Views.Panels;

public sealed record ModelOption(string Value, string DisplayText, string IconPath);

public partial class ModelSelector : OptionSelector
{
    private const double MinimumPopupWidth = 240;
    private const double MaximumPopupWidth = 420;
    private const double ModelRowHeight = 30;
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
    public ModelSelector()
    {
        InitializeComponent();
        ModelPopup.PlacementTarget = SelectorButton;
        UpdateButtonText();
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
        UpdateButtonText();
        if (ModelPopup?.IsOpen == true)
            RefreshModels();
    }

    private void ItemsSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateButtonText();
            if (ModelPopup?.IsOpen == true)
                RefreshModels();
        });
    }

    private void TogglePopup(object? sender, RoutedEventArgs e)
    {
        if (!HasModels())
        {
            UpdateButtonText();
            return;
        }

        if (ModelPopup.IsOpen)
        {
            ModelPopup.IsOpen = false;
            return;
        }

        // Measure the populated list before opening the popup. Opening it first
        // leaves the overlay sized to the initial 40px list height and clips
        // additional rows until another layout pass occurs.
        UpdateButtonText();
        RefreshModels();
        ModelPopup.IsOpen = true;
        if (ModelPopup.IsOpen)
        {
            Dispatcher.UIThread.Post(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }, DispatcherPriority.Input);
        }
    }

    private void UpdateButtonText()
    {
        var selectedText = SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(selectedText))
            selectedText = HasModels() ? "Choose a model" : "No models available";

        var separator = selectedText.IndexOf('/');
        var modelText = separator >= 0 ? selectedText[(separator + 1)..] : selectedText;
        SelectedModelText.Text = modelText;
    }

    private void FilterModels(object? sender, TextChangedEventArgs e) => RefreshModels();

    private void RefreshModels()
    {
        var query = SearchBox?.Text?.Trim() ?? string.Empty;
        var models = GetModels();
        var longestModelWidth = models.Length == 0
            ? 100
            : models.Max(model => GetModelDisplayName(model.ToString() ?? string.Empty).Length) * 8 + 82;
        ModelPopup.Width = Math.Clamp(longestModelWidth, MinimumPopupWidth, MaximumPopupWidth);
        _isRefreshing = true;
        try
        {
            ModelList.SelectedItem = null;
            var options = models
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
            ModelList.ItemsSource = options;
            ModelList.IsVisible = options.Length > 0;
            ModelList.Height = options.Length == 0
                ? 32
                : Math.Clamp(options.Length * ModelRowHeight, ModelRowHeight, 240);
            EmptyModelsText.Text = models.Length == 0
                ? "No models available"
                : "No models match your filter";
            EmptyModelsText.IsVisible = options.Length == 0;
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
            : "/Assets/Icons/new/sparkle.svg";

    private static string GetModelDisplayName(string value)
    {
        var separator = value.IndexOf('/');
        return separator >= 0 ? value[(separator + 1)..] : value;
    }

    private object[] GetModels() =>
        (ItemsSource ?? Enumerable.Empty<object>())
        .Cast<object>()
        .Where(model => !string.IsNullOrWhiteSpace(model.ToString()))
        .ToArray();

    private bool HasModels() => GetModels().Length > 0;
}
