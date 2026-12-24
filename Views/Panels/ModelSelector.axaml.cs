using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RevZ.Core.AI;

namespace RevZ.Views.Panels;

public sealed record ModelOption(string Value, string DisplayText, string IconPath);

public partial class ModelSelector : OptionSelector
{
    public static readonly StyledProperty<Control?> PopupPlacementTargetProperty =
        AvaloniaProperty.Register<ModelSelector, Control?>(nameof(PopupPlacementTarget));

    public static readonly StyledProperty<double> PopupMinimumWidthProperty =
        AvaloniaProperty.Register<ModelSelector, double>(nameof(PopupMinimumWidth));

    public static readonly StyledProperty<IReadOnlyList<string>> ReasoningEffortOptionsProperty =
        AvaloniaProperty.Register<ModelSelector, IReadOnlyList<string>>(nameof(ReasoningEffortOptions), Array.Empty<string>());

    public static readonly StyledProperty<string> SelectedReasoningEffortProperty =
        AvaloniaProperty.Register<ModelSelector, string>(nameof(SelectedReasoningEffort), ReasoningEfforts.Default,
            defaultBindingMode: BindingMode.TwoWay);

    public IReadOnlyList<string> ReasoningEffortOptions
    {
        get => GetValue(ReasoningEffortOptionsProperty);
        set => SetValue(ReasoningEffortOptionsProperty, value);
    }

    public string SelectedReasoningEffort
    {
        get => GetValue(SelectedReasoningEffortProperty);
        set => SetValue(SelectedReasoningEffortProperty, value);
    }

    public Control? PopupPlacementTarget
    {
        get => GetValue(PopupPlacementTargetProperty);
        set => SetValue(PopupPlacementTargetProperty, value);
    }

    public double PopupMinimumWidth
    {
        get => GetValue(PopupMinimumWidthProperty);
        set => SetValue(PopupMinimumWidthProperty, value);
    }

    private bool _updatingReasoningEffort;
    private bool _draggingReasoningEffort;
    private Point? _reasoningEffortTrackPress;

    private const double MinimumPopupWidth = 240;
    private const double MaximumPopupWidth = 420;
    private const double PopupEdgeAllowance = 4;
    private const double ModelRowHeight = 30;
    private bool _isRefreshing;
    private INotifyCollectionChanged? _itemsSubscription;

    private static readonly Dictionary<string, string> ProviderIcons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["deepseek"] = "/Assets/Icons/providers/deepseek.svg",
        ["openai"] = "/Assets/Icons/providers/openai.svg",
        ["anthropic"] = "/Assets/Icons/providers/anthropic.svg",
        ["google"] = "/Assets/Icons/providers/google.svg",
        ["meta"] = "/Assets/Icons/providers/meta.svg",
        ["mistral"] = "/Assets/Icons/providers/mistral.svg",
        ["xai"] = "/Assets/Icons/providers/xai.svg",
        ["qwen"] = "/Assets/Icons/providers/qwen.svg",
        ["subq"] = "/Assets/Icons/providers/subq.svg"
    };

    public ModelSelector()
    {
        InitializeComponent();
        ModelPopup.PlacementTarget = PopupPlacementTarget ?? SelectorButton;
        UpdateButtonText();
        ReasoningEffortSlider.PropertyChanged += (_, change) =>
        {
            if (change.Property != RangeBase.ValueProperty || _updatingReasoningEffort)
                return;

            UpdateReasoningEffortLabel(NearestReasoningEffort());

            if (!_draggingReasoningEffort)
                CommitReasoningEffort();
        };
        ReasoningEffortSlider.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(ReasoningEffortSlider).Properties.IsLeftButtonPressed)
            {
                _draggingReasoningEffort = true;

                if ((e.Source as Visual)?.FindAncestorOfType<Thumb>(includeSelf: true) is null)
                {
                    _reasoningEffortTrackPress = e.GetPosition(ReasoningEffortSlider);
                    ReasoningEffortSlider.Classes.Add("snapping");
                }
                else
                {
                    _reasoningEffortTrackPress = null;

                    // Interrupt a settling thumb at its visible position, without jumping to its target.
                    if (ReasoningEffortSlider.Classes.Contains("snapping")
                        && ReasoningEffortSlider.GetVisualDescendants().OfType<Track>().FirstOrDefault() is { } track)
                        ReasoningEffortSlider.SetCurrentValue(RangeBase.ValueProperty, track.Value);

                    ReasoningEffortSlider.Classes.Remove("snapping");
                }
            }
        }, RoutingStrategies.Tunnel);
        ReasoningEffortSlider.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_draggingReasoningEffort && _reasoningEffortTrackPress is { } start
                && ((Vector)(e.GetPosition(ReasoningEffortSlider) - start)).Length > 4)
            {
                _reasoningEffortTrackPress = null;
                ReasoningEffortSlider.Classes.Remove("snapping");
            }
        }, RoutingStrategies.Tunnel);
        ReasoningEffortSlider.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left)
                FinishReasoningEffortDrag();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        ReasoningEffortSlider.PointerCaptureLost += (_, _) => FinishReasoningEffortDrag();
        ReasoningEffortSlider.AddHandler(KeyDownEvent, (_, _) => ReasoningEffortSlider.Classes.Remove("snapping"), RoutingStrategies.Tunnel);
        ModelPopup.Closed += (_, _) =>
        {
            FinishReasoningEffortDrag();
            ReasoningEffortSlider.Classes.Remove("snapping");
        };
        UpdateReasoningEffort();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == PopupPlacementTargetProperty && ModelPopup is not null)
            ModelPopup.PlacementTarget = PopupPlacementTarget ?? SelectorButton;

        if (change.Property == PopupMinimumWidthProperty && ModelPopup is not null)
            UpdatePopupWidth();

        if (change.Property == ReasoningEffortOptionsProperty)
        {
            UpdateReasoningEffort();
            return;
        }

        if (change.Property == SelectedReasoningEffortProperty)
        {
            if (!_updatingReasoningEffort)
                UpdateReasoningEffort();

            return;
        }

        if (change.Property == SelectedItemProperty && SelectedModelText is not null)
        {
            UpdateButtonText();

            if (ModelPopup?.IsOpen == true && !_isRefreshing)
                SynchronizeModelSelection();
        }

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

    private void UpdateReasoningEffort()
    {
        if (ReasoningEffortSlider is null)
            return;

        var wasUpdating = _updatingReasoningEffort;
        _updatingReasoningEffort = true;

        try
        {
            ReasoningEffortSlider.Classes.Remove("snapping");
            var options = ReasoningEffortOptions;
            ReasoningEffortSlider.IsEnabled = options.Count > 1;
            ReasoningEffortSlider.Maximum = Math.Max(1, options.Count - 1);
            var index = options.ToList().IndexOf(SelectedReasoningEffort);
            ReasoningEffortSlider.Value = Math.Max(0, index);
            UpdateReasoningEffortLabel(index);
        }
        finally
        {
            _updatingReasoningEffort = wasUpdating;
        }
    }

    private int NearestReasoningEffort() => (int)Math.Round(ReasoningEffortSlider.Value, MidpointRounding.AwayFromZero);

    private void UpdateReasoningEffortLabel(int index)
    {
        if (ReasoningEffortOptions.Count <= 1)
        {
            ReasoningEffortLabel.Text = "Disabled";
            return;
        }

        ReasoningEffortLabel.Text = index < 0 || index >= ReasoningEffortOptions.Count ? "Default" : ReasoningEffortOptions[index] switch
        {
            "xhigh" => "Extra high",
            var text => char.ToUpperInvariant(text[0]) + text[1..]
        };
    }

    private void FinishReasoningEffortDrag()
    {
        if (!_draggingReasoningEffort)
            return;

        _draggingReasoningEffort = false;
        _reasoningEffortTrackPress = null;
        CommitReasoningEffort(animate: ModelPopup.IsOpen);
    }

    private void CommitReasoningEffort(bool animate = false)
    {
        var index = NearestReasoningEffort();

        if (index < 0 || index >= ReasoningEffortOptions.Count)
            return;

        _updatingReasoningEffort = true;

        try
        {
            ReasoningEffortSlider.Classes.Set("snapping", animate);
            ReasoningEffortSlider.SetCurrentValue(RangeBase.ValueProperty, (double)index);
            SetCurrentValue(SelectedReasoningEffortProperty, ReasoningEffortOptions[index]);
            UpdateReasoningEffortLabel(index);
        }
        finally
        {
            _updatingReasoningEffort = false;
        }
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
        var provider = separator > 0 ? selectedText[..separator] : "";
        var modelText = separator >= 0 ? selectedText[(separator + 1)..] : selectedText;

        SelectedModelIcon.Path = GetIconPath(provider);
        SelectedModelText.Text = modelText;
    }

    private void FilterModels(object? sender, TextChangedEventArgs e) => RefreshModels();

    private void RefreshModels()
    {
        var query = SearchBox?.Text?.Trim() ?? string.Empty;
        var models = GetModels();
        UpdatePopupWidth();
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
            ModelList.SelectedItem = CurrentModelOption();
            ModelList.IsVisible = options.Length > 0;
            ModelList.Height = options.Length == 0
                ? 32
                : Math.Clamp(options.Length * ModelRowHeight, ModelRowHeight, 180);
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

    private void UpdatePopupWidth()
    {
        var models = GetModels();
        var longestModelWidth = models.Length == 0
            ? 100
            : models.Max(model => GetModelDisplayName(model.ToString() ?? string.Empty).Length) * 8 + 110;
        ModelPopup.Width = Math.Max(PopupMinimumWidth,
            Math.Clamp(longestModelWidth, MinimumPopupWidth, MaximumPopupWidth)) + 2 * PopupEdgeAllowance;
    }

    private void SelectModel(object? sender, SelectionChangedEventArgs e)
    {
        if (_isRefreshing)
            return;

        if (ModelList.SelectedItem is ModelOption option)
            SetCurrentValue(SelectedItemProperty, option.Value);
        else
            SynchronizeModelSelection();
    }

    private ModelOption? CurrentModelOption() => ModelList.Items.OfType<ModelOption>().FirstOrDefault(option =>
        string.Equals(option.Value, SelectedItem?.ToString(), StringComparison.OrdinalIgnoreCase));

    private void SynchronizeModelSelection()
    {
        _isRefreshing = true;

        try
        {
            ModelList.SelectedItem = CurrentModelOption();
        }
        finally
        {
            _isRefreshing = false;
        }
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
