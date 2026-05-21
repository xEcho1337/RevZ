using System;
using System.Linq;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Revbro.Theme;

namespace Revbro.Views.Panels;

public partial class DecompilerToolView : UserControl
{
    private bool _editorConfigured;
    private TextEditor? _editor;

    public DecompilerToolView()
    {
        InitializeComponent();
    }

    private void OnDecompilerEditorAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not TextEditor editor)
            return;

        _editor = editor;
        if (_editorConfigured)
            return;

        editor.ShowLineNumbers = true;
        
        // this is needed because otherwise someone could select a part of the text,
        // then drag and drop it on another part, making the code wrong
        editor.SetValue(DragDrop.AllowDropProperty, false);
        editor.TextArea.SetValue(DragDrop.AllowDropProperty, false);
        editor.TextArea.TextView.SetValue(DragDrop.AllowDropProperty, false);

        editor.TextArea.TextView.LineTransformers.Add(new DecompilerColorizer());
        editor.TextArea.ReadOnlySectionProvider = new SmartWhitespaceSectionProvider(editor.Document);
        editor.TextArea.TextEntering += TextArea_TextEntering;
        editor.TextArea.AddHandler(KeyDownEvent, TextArea_KeyDown, RoutingStrategies.Tunnel);

        // live update when theme changes
        ThemeManager.ThemeChanged -= OnThemeChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;
        
        _editorConfigured = true;
    }

    private void OnDecompilerEditorDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_editor == null) return;
        
        _editor.TextArea.TextEntering -= TextArea_TextEntering;
        _editor.TextArea.RemoveHandler(KeyDownEvent, TextArea_KeyDown);

        // unsubscribe theme updates
        ThemeManager.ThemeChanged -= OnThemeChanged;

        _editor = null;
    }

    private void TextArea_TextEntering(object? sender, TextInputEventArgs e)
    {
        if (_editor == null || string.IsNullOrEmpty(e.Text)) return;

        // not even a whitespace lol
        if (!IsOnlyAllowedChars(e.Text))
        {
            e.Handled = true;
            return;
        }

        if (!IsPositionValidForWhitespace(_editor.Document, _editor.CaretOffset))
        {
            e.Handled = true;
        }
    }

    private void OnThemeChanged()
    {
        // Force the editor to re-colorize using the new ThemeManager.Current
        try
        {
            if (_editor == null) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _editor.TextArea.TextView.Redraw();
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[DecompilerToolView] Theme change handling failed: {ex}");
        }
    }

    private void TextArea_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_editor == null) return;

        var modifiers = e.KeyModifiers;
        var isControl = modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta);

        // no Ctrl + V or Ctrl + X allowed!
        if (isControl && e.Key is Key.V or Key.X)
        {
            e.Handled = true;
            return;
        }

        // intercept enter and tab
        if (e.Key is Key.Tab or Key.Enter)
        {
            if (!IsPositionValidForWhitespace(_editor.Document, _editor.CaretOffset))
            {
                e.Handled = true; 
            }
        }
    }

    public static bool IsPositionValidForWhitespace(TextDocument document, int offset)
    {
        var line = document.GetLineByOffset(offset);
        
        // if we are on new line characters (\r o \n)
        if (offset >= line.EndOffset)
            return true;

        // everything behind the caret is empty
        var textBefore = document.GetText(line.Offset, offset - line.Offset);
        if (textBefore.All(c => c is ' ' or '\t'))
            return true;
            
        // everything after the caret is empty
        var textAfter = document.GetText(offset, line.EndOffset - offset);
        if (textAfter.All(c => c is ' ' or '\t'))
            return true;
            
        // edge case: searches for the first real character (not space or tab) of the line
        // if on the left we find a ';' or a '{' or '}', it means we are between two instructions and it's safe to format
        for (var i = offset - 1; i >= line.Offset; i--)
        {
            var c = document.GetCharAt(i);
            if (c != ' ' && c != '\t')
            {
                return c is ';' or '{' or '}';
            }
        }
        
        return false;
    }

    private static bool IsOnlyAllowedChars(string text)
    {
        return text.All(c => c == ' ' || c == '\t' || c == '\n' || c == '\r');
    }
}

public class SmartWhitespaceSectionProvider(TextDocument document) : IReadOnlySectionProvider
{
    public bool CanInsert(int offset) => true;

    public IEnumerable<ISegment> GetDeletableSegments(ISegment segment)
    {
        var startLineNum = document.GetLineByOffset(segment.Offset).LineNumber;
        var endLineNum = document.GetLineByOffset(segment.EndOffset).LineNumber;

        for (var i = startLineNum; i <= endLineNum; i++)
        {
            var line = document.GetLineByNumber(i);
            var lineText = document.GetText(line.Offset, line.Length);

            var firstCodeChar = lineText.TakeWhile(c => c is ' ' or '\t').Count();
            var lastCodeChar = lineText.Length;
            
            while (lastCodeChar > firstCodeChar && (lineText[lastCodeChar - 1] == ' ' || lineText[lastCodeChar - 1] == '\t'))
            {
                lastCodeChar--;
            }

            var indentStart = line.Offset;
            var indentIntersection = GetIntersection(segment, indentStart, firstCodeChar);
            
            if (indentIntersection != null) yield return indentIntersection;

            var trailingStart = line.Offset + lastCodeChar;
            var trailingLength = line.EndOffset - trailingStart + line.DelimiterLength;
            
            var trailingIntersection = GetIntersection(segment, trailingStart, trailingLength);
            if (trailingIntersection != null) yield return trailingIntersection;
        }
    }

    private static ISegment? GetIntersection(ISegment userSelection, int zoneOffset, int zoneLength)
    {
        var start = Math.Max(userSelection.Offset, zoneOffset);
        var end = Math.Min(userSelection.EndOffset, zoneOffset + zoneLength);
        return start < end ? new AllowedSegment(start, end - start) : null;
    }
}

public class AllowedSegment(int offset, int length) : ISegment
{
    public int Offset { get; } = offset;
    public int Length { get; } = length;
    public int EndOffset => Offset + Length;
}