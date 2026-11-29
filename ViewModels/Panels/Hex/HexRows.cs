using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using RevZ.Core.Hex;
using RevZ.Theme;

namespace RevZ.ViewModels.Panels.Hex;

public sealed class HexSelection
{
    public int Anchor { get; set; }
    public int Caret { get; set; }
    public int Start => Math.Min(Anchor, Caret);
    public int End => Math.Max(Anchor, Caret);
}

public sealed class HexRow : INotifyPropertyChanged
{
    private readonly HexSelection _selection;
    private bool _isActive;
    private int _selectionStart;
    private int _selectionEnd;

    public event PropertyChangedEventHandler? PropertyChanged;
    public int Offset { get; }
    public string OffsetText { get; }
    public string Section { get; }
    public ReadOnlyMemory<byte> Bytes { get; }
    public int AsciiWidth { get; }
    public double EntropyOpacity { get; }
    public bool IsActive => _isActive;
    public int AsciiSelectionStart => _selectionStart;
    public int AsciiSelectionEnd => _selectionEnd;
    public int HexSelectionStart => HexCharacterIndex(_selectionStart);
    public int HexSelectionEnd => _selectionStart == _selectionEnd ? HexSelectionStart : HexCharacterIndex(_selectionEnd - 1) + 2;

    public HexRow(HexDocument document, HexSelection selection, int offset, int bytesPerRow)
    {
        _selection = selection;
        Offset = offset;
        OffsetText = offset.ToString("X8");
        Section = document.SectionAt(offset)?.Name ?? string.Empty;
        Bytes = document.Data.Slice(offset, Math.Min(bytesPerRow, document.Length - offset));
        AsciiWidth = (int)Math.Round(bytesPerRow * TextSizeManager.HexAsciiCharWidth);
        EntropyOpacity = .04 + document.EntropyAt(offset) / 8 * .18;
        Refresh();
    }

    public static int HexCharacterIndex(int column) => column * 3 + (column >= 8 ? 1 : 0);

    public void Refresh()
    {
        var active = _selection.Caret >= Offset && _selection.Caret < (long)Offset + Bytes.Length;
        if (_isActive != active)
        {
            _isActive = active;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        }
        var start = Math.Clamp(_selection.Start - Offset, 0, Bytes.Length);
        var end = (int)Math.Clamp((long)_selection.End - Offset + 1, 0, Bytes.Length);
        if (_selectionStart == start && _selectionEnd == end)
            return;
        _selectionStart = start;
        _selectionEnd = end;
    }
}

// Avalonia requests rows by index; the bounded cache keeps repeated lookups stable.
public sealed class HexRows(HexDocument document, HexSelection selection, int bytesPerRow) : IList
{
    private const int CacheCapacity = 256;
    private readonly Dictionary<int, HexRow> _cache = new();
    private readonly Queue<int> _cacheOrder = new();

    public int Count => (int)(((long)document.Length + bytesPerRow - 1) / bytesPerRow);
    public object? this[int index]
    {
        get
        {
            if (index < 0 || index >= Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            if (!_cache.TryGetValue(index, out var row))
            {
                if (_cache.Count == CacheCapacity)
                    _cache.Remove(_cacheOrder.Dequeue());
                row = new HexRow(document, selection, index * bytesPerRow, bytesPerRow);
                _cache.Add(index, row);
                _cacheOrder.Enqueue(index);
            }
            row.Refresh();
            return row;
        }
        set => throw new NotSupportedException();
    }
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int IndexOf(object? value) => value is HexRow row && row.Offset / bytesPerRow < Count ? row.Offset / bytesPerRow : -1;
    public bool Contains(object? value) => IndexOf(value) >= 0;
    public IEnumerator GetEnumerator()
    {
        for (var index = 0; index < Count; index++)
            yield return this[index];
    }
    public void CopyTo(Array array, int index)
    {
        for (var i = 0; i < Count; i++)
            array.SetValue(this[i], index + i);
    }
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
