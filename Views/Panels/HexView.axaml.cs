using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using RevZ.Core.Hex;
using RevZ.ViewModels.Panels.Hex;

namespace RevZ.Views.Panels;

public partial class HexView : UserControl
{
    private CancellationTokenSource? _searchCancellation;
    private bool _littleEndian = true;
    private string? _lastSearch;
    private readonly HexInspectorValue[] _inspectorValues =
    [
        new("u8 / i8"), new("u16 / i16"), new("u32 / i32"),
        new("u64 / i64"), new("f32"), new("f64")
    ];

    public HexView()
    {
        InitializeComponent();
        InspectorValues.ItemsSource = _inspectorValues;
        HexTable.SelectionChanged += (_, _) => UpdateSelection();
        AddHandler(KeyDownEvent, OnViewerKeyDown, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => CancelSearch();
    }

    public void SetDocument(HexDocument? document)
    {
        CancelSearch();
        _lastSearch = null;
        _littleEndian = document?.IsLittleEndian ?? true;
        FileLabel.Text = document is null ? "Hex" : $"{document.Name} · {FormatSize(document.Length)}";
        FileLabel.SetValue(ToolTip.TipProperty, FileLabel.Text);
        EndianButton.Content = _littleEndian ? "Little endian" : "Big endian";
        HexTable.SetDocument(document);
        MessageLabel.Text = "Read only";
    }

    public void GoToAddress(ulong address)
    {
        if (HexTable.Document?.TryGetOffset(address, out var offset) == true)
            HexTable.SelectRange(offset);
    }

    public void RefreshDocument(HexDocument document)
    {
        CancelSearch();
        _lastSearch = null;
        HexTable.RefreshDocument(document);
    }

    private static string FormatSize(int length)
        => length >= 1024 * 1024 ? $"{length / (1024.0 * 1024):0.##} MiB" : length >= 1024 ? $"{length / 1024.0:0.##} KiB" : $"{length} B";

    private void UpdateSelection()
    {
        var document = HexTable.Document;

        if (document is not { Length: > 0 })
        {
            SelectionStatus.Text = document is null ? "No file loaded" : "Empty file";
            InspectorOffset.Text = "No selection";
            foreach (var value in _inspectorValues)
                value.Value = "—";
            return;
        }

        var start = HexTable.SelectionStart;
        var length = HexTable.SelectionLength;
        var section = document.SectionAt(start)?.Name ?? "Unmapped";
        var range = length == 1 ? $"0x{start:X8}" : $"0x{start:X8}–0x{start + length - 1:X8}";
        SelectionStatus.Text = $"{range} · {length:N0} B · {section}";

        if (InspectorPanel.IsVisible)
        {
            InspectorOffset.Text = $"@ 0x{start:X8} · entropy {document.EntropyAt(start):0.00}";
            var values = document.Inspect(start, _littleEndian);
            for (var index = 0; index < _inspectorValues.Length; index++)
                _inspectorValues[index].Value = values[index].Value;
        }
    }

    private void ToggleHeatmap(object? sender, RoutedEventArgs e)
        => HexTable.Heatmap = HeatmapButton.IsChecked == true;

    private void ToggleInspector(object? sender, RoutedEventArgs e)
    {
        InspectorPanel.IsVisible = InspectButton.IsChecked == true;
        UpdateSelection();
    }

    private void ToggleEndian(object? sender, RoutedEventArgs e)
    {
        _littleEndian = !_littleEndian;
        EndianButton.Content = _littleEndian ? "Little endian" : "Big endian";
        UpdateSelection();
    }

    private void OffsetKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        var input = OffsetInput.Text?.Trim() ?? string.Empty;

        if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            input = input[2..];

        if (!ulong.TryParse(input, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var offset) ||
            HexTable.Document is not { } document || offset >= (ulong)document.Length)
        {
            MessageLabel.Text = "Offset outside file";
            return;
        }

        HexTable.SelectRange((int)offset);
        HexTable.FocusTable();
        MessageLabel.Text = "Read only";
    }

    private void SearchChanged(object? sender, TextChangedEventArgs e)
    {
        CancelSearch();
        _lastSearch = null;

        if (MessageLabel is not null)
            MessageLabel.Text = "Read only";
    }

    private void SearchModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        CancelSearch();
        _lastSearch = null;

        if (SearchInput is not null)
            SearchInput.PlaceholderText = SearchMode.SelectedIndex == 1 ? "Find UTF-8 text…" : "Find bytes…";
    }

    private async void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        await FindAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    private async void FindNext(object? sender, RoutedEventArgs e) => await FindAsync(false);

    private async void FindPrevious(object? sender, RoutedEventArgs e) => await FindAsync(true);

    private async Task FindAsync(bool backwards)
    {
        CancelSearch();

        if (HexTable.Document is not { } document || string.IsNullOrEmpty(SearchInput.Text))
            return;

        var query = SearchInput.Text;
        HexPattern pattern;

        if (SearchMode.SelectedIndex == 1)
            pattern = HexPattern.FromText(query);
        else if (!HexPattern.TryParse(query, out pattern))
        {
            MessageLabel.Text = "Use hex pairs or ?? wildcards";
            return;
        }

        var key = $"{SearchMode.SelectedIndex}:{query}";
        var start = _lastSearch == key
            ? HexTable.SelectionStart + (backwards ? -1 : 1)
            : HexTable.SelectionStart;
        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        MessageLabel.Text = "Searching…";

        try
        {
            var offset = await Task.Run(() => document.Find(pattern, start, backwards, cancellation.Token), cancellation.Token);

            if (cancellation.IsCancellationRequested || !ReferenceEquals(document, HexTable.Document))
                return;

            _lastSearch = key;

            if (offset < 0)
            {
                MessageLabel.Text = "No matches";
                return;
            }

            HexTable.SelectRange(offset, pattern.Bytes.Length);
            MessageLabel.Text = $"Match at 0x{offset:X8}";
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;

            cancellation.Dispose();
        }
    }

    private void CancelSearch()
    {
        _searchCancellation?.Cancel();
        _searchCancellation = null;

        if (MessageLabel?.Text == "Searching…")
            MessageLabel.Text = "Read only";
    }

    private async void CopyHex(object? sender, RoutedEventArgs e) => await CopyAsync(false);

    private async void CopyText(object? sender, RoutedEventArgs e) => await CopyAsync(true);

    private async Task CopyAsync(bool asText)
    {
        if (HexTable.Document is not { } document || HexTable.SelectionLength == 0)
            return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;

        if (clipboard is null)
            return;

        var start = HexTable.SelectionStart;
        var length = HexTable.SelectionLength;
        MessageLabel.Text = "Copying…";

        try
        {
            var text = await Task.Run(() => asText
                ? Encoding.UTF8.GetString(document.Data.Span.Slice(start, length))
                : document.FormatHex(start, length));
            await clipboard.SetTextAsync(text);
            MessageLabel.Text = $"Copied {length:N0} B";
        }
        catch (Exception ex)
        {
            MessageLabel.Text = $"Unable to copy: {ex.Message}";
        }
    }

    private async void CopyOffset(object? sender, RoutedEventArgs e)
    {
        if (HexTable.Document is null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;

        try
        {
            await clipboard.SetTextAsync($"0x{HexTable.SelectionStart:X8}");
            MessageLabel.Text = "Offset copied";
        }
        catch (Exception ex)
        {
            MessageLabel.Text = $"Unable to copy: {ex.Message}";
        }
    }

    private void SelectAll(object? sender, RoutedEventArgs e)
    {
        if (HexTable.Document is { } document)
            HexTable.SelectRange(0, document.Length);
    }

    private async void OnViewerKeyDown(object? sender, KeyEventArgs e)
    {
        var command = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;

        if (command && e.Key is Key.F or Key.G)
        {
            var input = e.Key == Key.F ? SearchInput : OffsetInput;
            input.Focus();
            input.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F3)
        {
            e.Handled = true;
            await FindAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }
        else if (command && e.Key == Key.C && HexTable.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            await CopyAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }
        else if (e.Key == Key.Escape && (SearchInput.IsFocused || OffsetInput.IsFocused))
        {
            HexTable.FocusTable();
            e.Handled = true;
        }
    }
}
