using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Svg.Skia;
using RevZ.Core.Utils;
using RevZ.Core;
using RevZ.Core.Patching;
using RevZ.Theme;

namespace RevZ.Views.Panels;

public partial class DisassemblyView : UserControl
{
    public static readonly StyledProperty<bool> ShowInstructionBytesProperty =
        AvaloniaProperty.Register<DisassemblyView, bool>(nameof(ShowInstructionBytes), defaultValue: true);

    public static readonly StyledProperty<double> InstructionBytesWidthProperty =
        AvaloniaProperty.Register<DisassemblyView, double>(nameof(InstructionBytesWidth));

    public static readonly StyledProperty<double> AddressColumnWidthProperty =
        AvaloniaProperty.Register<DisassemblyView, double>(nameof(AddressColumnWidth), defaultValue: 100);

    public static readonly StyledProperty<double> MnemonicColumnWidthProperty =
        AvaloniaProperty.Register<DisassemblyView, double>(nameof(MnemonicColumnWidth), defaultValue: 100);

    public bool ShowInstructionBytes
    {
        get => GetValue(ShowInstructionBytesProperty);
        set => SetValue(ShowInstructionBytesProperty, value);
    }

    public double InstructionBytesWidth
    {
        get => GetValue(InstructionBytesWidthProperty);
        private set => SetValue(InstructionBytesWidthProperty, value);
    }

    public double AddressColumnWidth
    {
        get => GetValue(AddressColumnWidthProperty);
        private set => SetValue(AddressColumnWidthProperty, value);
    }

    public double MnemonicColumnWidth
    {
        get => GetValue(MnemonicColumnWidthProperty);
        private set => SetValue(MnemonicColumnWidthProperty, value);
    }

    private ObservableCollection<DisassemblyEntry>? _pendingItems;
    private Dictionary<DisassemblyEntry, int>? _itemIndices;
    private readonly HashSet<int> _jumpTargetIndices = [];
    private const string JumpTargetClass = "jump-target";
    private InstructionEntry? _contextInstruction;

    public event EventHandler<InstructionPatchRequestedEventArgs>? PatchRequested;

    public DisassemblyView()
    {
        InitializeComponent();

        DisassemblyList.SizeChanged += (_, _) => SyncJumpGraph();
        DisassemblyList.AddHandler(PointerPressedEvent, OnContextPointerPressed, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => TextSizeManager.Changed += OnTextSizeChanged;
        DetachedFromVisualTree += (_, _) => TextSizeManager.Changed -= OnTextSizeChanged;
        UpdateColumnWidths();
    }

    private void OnTextSizeChanged()
    {
        UpdateColumnWidths();

        if (_pendingItems is null)
            return;

        Dispatcher.UIThread.Post(() => UpdateInstructionBytesWidth(_pendingItems), DispatcherPriority.Loaded);
    }

    private void UpdateColumnWidths()
    {
        AddressColumnWidth = 100 * TextSizeManager.Scale;
        MnemonicColumnWidth = 100 * TextSizeManager.Scale;
    }

    private void OnContextPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(DisassemblyList).Properties.IsRightButtonPressed)
            return;

        var row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        _contextInstruction = row?.DataContext as InstructionEntry;

        if (_contextInstruction is not null && row?.IsSelected == false)
            DisassemblyList.SelectedItem = _contextInstruction;

        UpdatePatchAvailability();
    }

    private void UpdatePatchAvailability()
        => PatchInstructionMenuItem.IsEnabled = DisassemblyList.SelectedItems?.Count == 1
            && _contextInstruction is { Instruction.Bytes.Length: > 0 }
            && ReferenceEquals(DisassemblyList.SelectedItem, _contextInstruction);

    private void PatchInstruction_OnClick(object? sender, RoutedEventArgs e)
    {
        if (PatchInstructionMenuItem.IsEnabled && _contextInstruction is { } entry
            && DisassemblyList.SelectedItems?.Count == 1 && ReferenceEquals(DisassemblyList.SelectedItem, entry))
            PatchRequested?.Invoke(this, new InstructionPatchRequestedEventArgs(entry.Instruction));
    }

    public void SelectInstruction(ulong address)
    {
        var entry = _pendingItems?.OfType<InstructionEntry>().FirstOrDefault(entry => entry.Address == address);

        if (entry is null)
            return;

        DisassemblyList.SelectedItem = entry;
        DisassemblyList.ScrollIntoView(entry);
    }

    public void RefreshInstructions(IEnumerable<AsmInstruction> instructions)
    {
        if (_pendingItems is null || _itemIndices is null)
            return;

        var replacements = instructions.GroupBy(instruction => instruction.Address)
            .ToDictionary(group => group.Key, group => group.First());
        var selection = DisassemblyList.SelectedItems?.OfType<InstructionEntry>()
            .Select(entry => entry.Address).ToHashSet() ?? [];
        var offset = _scrollViewer?.Offset;
        _contextInstruction = null;
        PatchInstructionMenuItem.IsEnabled = false;
        for (var index = 0; index < _pendingItems.Count; index++)
        {
            if (_pendingItems[index] is not InstructionEntry old || !replacements.TryGetValue(old.Address, out var instruction))
                continue;

            var entry = new InstructionEntry
            {
                Address = instruction.Address,
                Instruction = instruction,
                Comment = instruction.Comment ?? string.Empty
            };
            _itemIndices.Remove(old);
            _itemIndices[entry] = index;
            _pendingItems[index] = entry;

            if (selection.Contains(entry.Address))
                DisassemblyList.SelectedItems?.Add(entry);
        }
        JumpGraph.SetItems(_pendingItems);
        Dispatcher.UIThread.Post(() =>
        {
            if (_scrollViewer is not null && offset.HasValue)
                _scrollViewer.Offset = offset.Value;

            SyncJumpGraph();
        }, DispatcherPriority.Loaded);
    }

    public void SetItems(IEnumerable<DisassemblyEntry> items)
    {
        _pendingItems = new ObservableCollection<DisassemblyEntry>(items);
        _contextInstruction = null;
        PatchInstructionMenuItem.IsEnabled = false;
        UpdateInstructionBytesWidth(_pendingItems);

        _itemIndices = new Dictionary<DisassemblyEntry, int>(_pendingItems.Count);
        for (var i = 0; i < _pendingItems.Count; i++)
            _itemIndices[_pendingItems[i]] = i;

        DisassemblyList?.ItemsSource = _pendingItems;
        JumpGraph?.SetItems(_pendingItems);

        _jumpTargetIndices.Clear();
        UpdateJumpTargetHighlights();
    }

    public async Task SetItemsIncrementallyAsync(IReadOnlyList<DisassemblyEntry> items)
    {
        UpdateInstructionBytesWidth(items);
        _contextInstruction = null;
        PatchInstructionMenuItem.IsEnabled = false;
        _pendingItems = [];
        DisassemblyList?.ItemsSource = _pendingItems;

        const int batchSize = 500;
        for (var offset = 0; offset < items.Count; offset += batchSize)
        {
            var end = Math.Min(offset + batchSize, items.Count);
            for (var index = offset; index < end; index++)
                _pendingItems.Add(items[index]);

            // Let Avalonia render the current batch before adding the next one.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }

        _itemIndices = new Dictionary<DisassemblyEntry, int>(_pendingItems.Count);
        for (var i = 0; i < _pendingItems.Count; i++)
            _itemIndices[_pendingItems[i]] = i;

        JumpGraph?.SetItems(_pendingItems);
        _jumpTargetIndices.Clear();
        UpdateJumpTargetHighlights();
    }

    private void UpdateInstructionBytesWidth(IEnumerable<DisassemblyEntry> items)
    {
        var maxByteCount = items.OfType<InstructionEntry>()
            .Select(entry => entry.Instruction.Bytes.Length)
            .DefaultIfEmpty(0)
            .Max();

        if (maxByteCount == 0)
        {
            InstructionBytesWidth = 0;
            return;
        }

        var measurement = new TextBlock
        {
            Text = new string('0', maxByteCount * 3 - 1),
            FontFamily = this.FindResource("CodeFont") as FontFamily ?? FontFamily,
            FontSize = TextSizeManager.DisassemblyFontSize
        };
        measurement.Measure(Size.Infinity);
        InstructionBytesWidth = Math.Ceiling(measurement.DesiredSize.Width) + 16;
    }

    public void ScrollToFunction(string name)
    {
        if (DisassemblyList?.Items is not System.Collections.IList items)
            return;

        foreach (var item in items)
        {
            if (item is not FunctionEntry label || label.Name != name)
                continue;

            DisassemblyList.ScrollIntoView(item);
            Dispatcher.UIThread.Post(() => AlignItemToTop(item));
            return;
        }
    }

    public void ScrollToSection(ulong address)
    {
        if (DisassemblyList?.Items is not System.Collections.IList items)
            return;

        foreach (var item in items)
        {
            if (item is not CommentEntry comment || comment.Address != address)
                continue;

            DisassemblyList.ScrollIntoView(item);
            Dispatcher.UIThread.Post(() => AlignItemToTop(item));
            return;
        }
    }

    private void AlignItemToTop(object item)
    {
        if (DisassemblyList?.Items is not System.Collections.IList items)
            return;

        var index = items.IndexOf(item);

        if (index < 0)
            return;

        var container = DisassemblyList.ContainerFromIndex(index);

        if (container == null)
            return;

        var scrollViewer = DisassemblyList.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();

        if (scrollViewer == null)
            return;

        var point = container.TranslatePoint(new Point(0, 0), DisassemblyList);

        if (!point.HasValue)
            return;

        var offset = scrollViewer.Offset;
        scrollViewer.Offset = new Vector(offset.X, offset.Y + point.Value.Y);
    }

    private void OnDisassemblyListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DisassemblyList == null)
            return;

        // Clicking a row normally moves the keyboard focus there; make sure clicks on empty
        // space inside the panel do not leave the focus on another panel, otherwise Ctrl+C
        // would be handled by that panel instead of the disassembly list.
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();

        if (focused is Visual visual
            && (ReferenceEquals(visual, DisassemblyList) || DisassemblyList.IsVisualAncestorOf(visual)))
            return;

        DisassemblyList.Focus();
    }

    private async void DisassemblyList_KeyDown(object? sender, KeyEventArgs e)
    {
        var hasCopyModifier = e.KeyModifiers.HasFlag(KeyModifiers.Control)
                              || e.KeyModifiers.HasFlag(KeyModifiers.Meta);

        // Ctrl+C on every platform, Ctrl+Insert is the traditional Linux/Unix alternative.

        if (!hasCopyModifier || (e.Key != Key.C && e.Key != Key.Insert))
            return;

        if (sender is not ListBox listBox || listBox.SelectedItems == null || listBox.SelectedItems.Count == 0)
            return;

        var textToCopy = BuildCopyText(listBox, e.KeyModifiers.HasFlag(KeyModifiers.Shift));

        if (string.IsNullOrEmpty(textToCopy))
            return;

        e.Handled = true;

        await CopyToClipboardAsync(textToCopy);
    }

    private static string BuildCopyText(ListBox listBox, bool includeAddress)
    {
        var sb = new StringBuilder();
        var selectedEntries = listBox.SelectedItems!.Cast<object>().ToHashSet();

        foreach (var item in listBox.Items)
        {
            if (item == null || !selectedEntries.Contains(item))
                continue;

            switch (item)
            {
                case InstructionEntry ins:
                    // only if ALT is pressed then copy the address

                    if (includeAddress)
                        sb.Append(ins.AddressFormatted.PadRight(12));

                    sb.Append(ins.Instruction?.Mnemonic.PadRight(8));
                    sb.Append(string.Join(", ", ins.Instruction?.Operands.Select(OperandFormatter.Format) ?? []));

                    if (ins.HasComment)
                        sb.Append($"  ; {ins.Comment}");

                    sb.AppendLine();
                    break;
                case FunctionEntry function:
                    sb.AppendLine($"{function.AddressFormatted.PadRight(12)}{function.Name}:");
                    break;
                case LabelEntry label:
                    sb.AppendLine($"{label.AddressFormatted.PadRight(12)}{label.Name}:");
                    break;
                case CommentEntry comment:
                    sb.AppendLine(comment.Value);
                    break;
                case DataEntry data:
                    sb.AppendLine($"{data.AddressFormatted.PadRight(12)}{data.Text}");
                    break;
            }
        }

        return sb.ToString();
    }

    private async Task CopyToClipboardAsync(string text)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;

            if (clipboard == null)
                return;

            var dataTransfer = new DataTransfer();
            dataTransfer.Add(DataTransferItem.CreateText(text));

            await clipboard.SetDataAsync(dataTransfer);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to copy the disassembly selection: {ex}");
        }
    }

    private ScrollViewer? _scrollViewer;

    private void OnDisassemblyListAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (DisassemblyList is not null && _pendingItems != null)
            DisassemblyList.ItemsSource = _pendingItems;

        Dispatcher.UIThread.Post(FindScrollViewer);
        Dispatcher.UIThread.Post(SyncJumpGraph, DispatcherPriority.Loaded);
    }

    private void FindScrollViewer()
    {
        _scrollViewer = DisassemblyList
            .GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();

        if (_scrollViewer != null)
            _scrollViewer.ScrollChanged += OnScrollChanged;
    }

    private void OnDisassemblyListDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_scrollViewer is not null)
            _scrollViewer.ScrollChanged -= OnScrollChanged;

        _scrollViewer = null;
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        SyncJumpGraph();
    }

    private void OnDisassemblySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdatePatchAvailability();
        UpdateJumpTargetHighlights();
    }

    /// <summary>
    /// Highlights the rows reached by the currently selected jump instructions.
    /// </summary>

    private void UpdateJumpTargetHighlights()
    {
        if (JumpGraph == null || DisassemblyList == null || _itemIndices == null)
            return;

        _jumpTargetIndices.Clear();

        if (DisassemblyList.SelectedItems is { } SelectedItems)
        {
            foreach (var item in SelectedItems)
            {
                if (item is not InstructionEntry entry)
                    continue;

                if (!_itemIndices.TryGetValue(entry, out var sourceIndex))
                    continue;

                foreach (var targetIndex in JumpGraph.GetTargetIndices(sourceIndex))
                    _jumpTargetIndices.Add(targetIndex);
            }
        }

        foreach (var container in DisassemblyList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            var isTarget = container.DataContext is DisassemblyEntry entry
                           && _itemIndices.TryGetValue(entry, out var index)
                           && _jumpTargetIndices.Contains(index);

            if (isTarget)
                container.Classes.Add(JumpTargetClass);
            else
                container.Classes.Remove(JumpTargetClass);
        }
    }

    /// <summary>
    /// Keeps the jump graph glued to the list: the visible row closest to the middle of the
    /// viewport is used as an anchor, every other row is placed relative to it.
    /// </summary>

    private void SyncJumpGraph()
    {
        if (JumpGraph == null || DisassemblyList == null || _itemIndices == null)
            return;

        var containers = DisassemblyList.GetVisualDescendants().OfType<ListBoxItem>().ToList();

        if (containers.Count == 0)
        {
            JumpGraph.ClearAnchor();
            return;
        }

        var center = JumpGraph.Bounds.Height / 2;
        var bestIndex = -1;
        var bestTop = 0.0;
        var bestDistance = double.MaxValue;

        foreach (var container in containers)
        {
            if (container.DataContext is not DisassemblyEntry entry)
                continue;

            if (!_itemIndices.TryGetValue(entry, out var index))
                continue;

            JumpGraph.RecordRowHeight(entry, container.Bounds.Height);

            var position = container.TranslatePoint(new Point(0, 0), JumpGraph);

            if (position is not { } point)
                continue;

            var distance = Math.Abs(point.Y + container.Bounds.Height / 2 - center);

            if (distance >= bestDistance)
                continue;

            bestDistance = distance;
            bestIndex = index;
            bestTop = point.Y;
        }

        if (bestIndex < 0)
            JumpGraph.ClearAnchor();
        else
            JumpGraph.SetAnchor(bestIndex, bestTop);

        UpdateJumpTargetHighlights();
    }
}
