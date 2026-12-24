using System;
using System.Collections.Generic;

namespace RevZ.Views.Controls;

/// <summary>Source text shared by the code views of a function tab.</summary>
public sealed class CodeDocument(string text = "")
{
    private string _text = text;
    private int[]? _lineStarts;

    public event EventHandler? TextChanged;

    public string Text
    {
        get => _text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_text == value)
                return;
            _text = value;
            _lineStarts = null;
            TextChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public int TextLength => _text.Length;
    public int LineCount => LineStarts.Length;

    public int GetLineNumber(int offset)
    {
        offset = Math.Clamp(offset, 0, TextLength);
        var index = Array.BinarySearch(LineStarts, offset);
        return index >= 0 ? index + 1 : ~index;
    }

    public int GetLineOffset(int line) => LineStarts[Math.Clamp(line - 1, 0, LineCount - 1)];

    private int[] LineStarts
    {
        get
        {
            if (_lineStarts != null)
                return _lineStarts;
            var starts = new List<int> { 0 };
            for (var index = 0; index < _text.Length; index++)
            {
                if (_text[index] == '\r')
                {
                    if (index + 1 < _text.Length && _text[index + 1] == '\n')
                        index++;
                    starts.Add(index + 1);
                }
                else if (_text[index] == '\n')
                    starts.Add(index + 1);
            }
            return _lineStarts = starts.ToArray();
        }
    }
}
