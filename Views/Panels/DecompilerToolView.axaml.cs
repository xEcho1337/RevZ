using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Revbro.Theme;

namespace Revbro.Views.Panels;

public partial class DecompilerToolView : UserControl, INotifyPropertyChanged
{
    private bool _editorConfigured;
    private TextEditor? _editor;
    private TabData? _selectedTab;

    public ObservableCollection<TabData> Tabs { get; } = [];

    public TabData? SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (_selectedTab == value) return;
            
            _selectedTab?.IsSelected = false;
            _selectedTab = value;
            
            _selectedTab?.IsSelected = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedTab)));

            if (_editor is not null && _selectedTab is not null)
                _editor.Document = _selectedTab.Document;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public DecompilerToolView()
    {
        InitializeComponent();
        DataContext = this;

        OpenTab("main", """
                        int32_t main(int32_t argc, char** argv)
                        {
                            if (argc < 2)
                            {
                                printf("Usage: %s <input_file>\n", argv[0]);
                                return 1;
                            }

                            int32_t fd = open(argv[1], O_RDONLY);
                            if (fd < 0)
                            {
                                perror("open");
                                return 1;
                            }

                            char header[16];
                            read(fd, header, 16);
                            uint32_t magic = *(uint32_t*)header;

                            if (magic != 0xDEADBEEF)
                            {
                                printf("Invalid magic: 0x%X\n", magic);
                                close(fd);
                                return 1;
                            }

                            int32_t result = process_file(fd);
                            close(fd);
                            return result;
                        }
                        """);

        OpenTab("validate_input", """
                                  bool validate_input(const char* buffer, size_t length)
                                  {
                                      if (buffer == NULL || length == 0)
                                          return false;

                                      if (length > MAX_BUFFER_SIZE)
                                      {
                                          fprintf(stderr, "Input too large: %zu bytes\n", length);
                                          return false;
                                      }

                                      uint32_t checksum = 0;
                                      for (size_t i = 0; i < length; i++)
                                      {
                                          checksum += (uint8_t)buffer[i];
                                          checksum = (checksum << 1) | (checksum >> 31);
                                      }

                                      if (checksum != expected_checksum)
                                      {
                                          printf("Checksum mismatch: got 0x%X, expected 0x%X\n",
                                                 checksum, expected_checksum);
                                          return false;
                                      }

                                      return true;
                                  }
                                  """);

        OpenTab("xor_decrypt", """
                               void xor_decrypt(uint8_t* data, size_t size, uint32_t key)
                               {
                                   uint32_t state = key;
                                   uint8_t* end = data + size;

                                   while (data < end)
                                   {
                                       state = state * 0x41C64E6D + 0x3039;
                                       *data ^= (uint8_t)(state >> 16);
                                       data++;
                                   }
                               }
                               """);
    }

    public TabData OpenTab(string name, TextDocument document)
    {
        var existing = Tabs.FirstOrDefault(t => t.Name == name);
        if (existing is not null)
        {
            SelectedTab = existing;
            return existing;
        }

        var tab = new TabData(name, document);
        Tabs.Add(tab);
        SelectedTab = tab;
        return tab;
    }

    public TabData OpenTab(string name, string text)
    {
        var existing = Tabs.FirstOrDefault(t => t.Name == name);
        if (existing is not null)
        {
            existing.Document.Text = text;
            SelectedTab = existing;
            return existing;
        }

        var doc = new TextDocument(text);
        var tab = new TabData(name, doc);
        Tabs.Add(tab);
        SelectedTab = tab;
        return tab;
    }

    public void CloseTab(TabData tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;

        Tabs.RemoveAt(index);

        if (ReferenceEquals(SelectedTab, tab))
        {
            if (Tabs.Count > 0)
                SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
            else if (_editor is not null)
                _editor.Text = "/* Decompile a binary to get started */";
        }
    }

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        Console.WriteLine("Cliccked! " + sender);
        if (sender is not Border { DataContext: TabData tab })
            return;

        SelectedTab = tab;
    }

    private void CloseTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TabData tab })
            return;

        CloseTab(tab);
        e.Handled = true;
    }

    private void OnDecompilerEditorAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not TextEditor editor)
            return;

        _editor = editor;
        if (_editorConfigured)
            return;

        editor.ShowLineNumbers = true;
        
        var separator = DecompilerEditor.TextArea.LeftMargins
            .FirstOrDefault(x => x.GetType().Name.Equals("Line"));
        if (separator is Line control)
        {
            control.Stroke = Brushes.Transparent;
        }

        // DecompilerEditor.TextArea.LeftMargins.Remove(separator);

        editor.SetValue(DragDrop.AllowDropProperty, false);
        editor.TextArea.SetValue(DragDrop.AllowDropProperty, false);
        editor.TextArea.TextView.SetValue(DragDrop.AllowDropProperty, false);

        editor.TextArea.TextView.LineTransformers.Add(new DecompilerColorizer());
        editor.TextArea.ReadOnlySectionProvider = new SmartWhitespaceSectionProvider(editor.Document);
        editor.TextArea.TextEntering += TextArea_TextEntering;
        editor.TextArea.AddHandler(KeyDownEvent, TextArea_KeyDown, RoutingStrategies.Tunnel);

        ThemeManager.ThemeChanged -= OnThemeChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;

        _editorConfigured = true;

        if (SelectedTab is not null)
            editor.Document = SelectedTab.Document;
    }

    private void OnDecompilerEditorDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_editor == null) return;

        _editor.TextArea.TextEntering -= TextArea_TextEntering;
        _editor.TextArea.RemoveHandler(KeyDownEvent, TextArea_KeyDown);

        ThemeManager.ThemeChanged -= OnThemeChanged;

        _editor = null;
    }

    private void TextArea_TextEntering(object? sender, TextInputEventArgs e)
    {
        if (_editor == null || string.IsNullOrEmpty(e.Text)) return;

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

        if (isControl && e.Key is Key.V or Key.X)
        {
            e.Handled = true;
            return;
        }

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

        if (offset >= line.EndOffset)
            return true;

        var textBefore = document.GetText(line.Offset, offset - line.Offset);
        if (textBefore.All(c => c is ' ' or '\t'))
            return true;

        var textAfter = document.GetText(offset, line.EndOffset - offset);
        if (textAfter.All(c => c is ' ' or '\t'))
            return true;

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

public class TabData(string name, TextDocument document) : INotifyPropertyChanged
{
    private static readonly SolidColorBrush TabActiveBg = new(Color.Parse("#0D1117"));
    private static readonly SolidColorBrush TabInactiveBg = new(Color.Parse("#161B22"));

    public string Name { get; set; } = name;
    public TextDocument Document { get; set; } = document;

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Background)));
        }
    }

    public IBrush Background => IsSelected ? TabActiveBg : TabInactiveBg;

    public event PropertyChangedEventHandler? PropertyChanged;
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
