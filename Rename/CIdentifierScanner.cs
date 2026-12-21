using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RevZ.Rename;

public readonly record struct IdentToken(int Offset, int Length)
{
    public int End => Offset + Length;
}

public sealed record RenameTarget(
    string Name,
    IdentToken Primary,
    IReadOnlyList<IdentToken> Occurrences,
    IReadOnlySet<string> ScopeIdentifiers,
    int ScopeStart,
    int ScopeEnd,
    bool IsFunction);

public static class CIdentifierScanner
{
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "auto", "break", "case", "char", "const", "continue", "default", "do", "double", "else", "enum",
        "extern", "float", "for", "goto", "if", "inline", "int", "long", "register", "restrict", "return",
        "short", "signed", "sizeof", "static", "struct", "switch", "typedef", "union", "unsigned", "void",
        "volatile", "while", "bool", "true", "false", "NULL",
        "size_t", "ssize_t", "uintptr_t", "intptr_t", "ptrdiff_t", "off_t", "wchar_t", "FILE",
        "stdin", "stdout", "stderr",
        "uint", "ulong", "ushort", "uchar", "byte", "sbyte", "word", "dword", "qword",
        "longlong", "ulonglong", "code", "float10", "string",
        "BOOL", "BYTE", "WORD", "DWORD", "QWORD", "_BYTE", "_WORD", "_DWORD", "_QWORD", "_BOOL"
    };

    private static readonly Regex IdentifierRegex = new(@"^[A-Za-z_][A-Za-z0-9_]*$");
    private static readonly Regex ReservedTypeRegex = new(@"^(u?int\d+_t|undefined\d*|__u?int\d+|_?unknown\d*(?:_t)?)$");
    public static bool IsReserved(string name) => Reserved.Contains(name) || ReservedTypeRegex.IsMatch(name);
    public static bool IsValidIdentifier(string name) => IdentifierRegex.IsMatch(name) && !IsReserved(name);

    public static RenameTarget? Resolve(string text, int caretOffset, Func<string, bool>? isKnownFunction = null)
    {
        var scan = Scan(text);
        var hit = scan.Identifiers.FirstOrDefault(t => t.Offset <= caretOffset && caretOffset <= t.End);
        if (hit.Length == 0) return null;

        var name = text.Substring(hit.Offset, hit.Length);
        if (IsReserved(name) || IsMemberAccess(text, hit.Offset)) return null;

        var isFunction = IsFollowedByCall(text, hit.End) || (isKnownFunction?.Invoke(name) ?? false);
        var (scopeStart, scopeEnd) = isFunction ? (0, text.Length) : GetScope(scan, hit.Offset, text.Length);

        var occurrences = new List<IdentToken>();
        var others = new HashSet<string>(StringComparer.Ordinal);

        foreach (var token in scan.Identifiers)
        {
            if (token.Offset < scopeStart || token.End > scopeEnd || IsMemberAccess(text, token.Offset)) continue;
            if (text.AsSpan(token.Offset, token.Length).SequenceEqual(name.AsSpan())) occurrences.Add(token);
            else others.Add(text.Substring(token.Offset, token.Length));
        }

        return new RenameTarget(name, hit, occurrences, others, scopeStart, scopeEnd, isFunction);
    }
    
    private sealed class ScanResult
    {
        public List<IdentToken> Identifiers { get; } = [];
        public List<(int Open, int Close)> TopLevelBlocks { get; } = [];
    }

    private static ScanResult Scan(string t)
    {
        var r = new ScanResult();
        int depth = 0, blockStart = -1, i = 0, n = t.Length;

        while (i < n)
        {
            var c = t[i];

            if (c == '/' && i + 1 < n && t[i + 1] == '/')
            {
                i = t.IndexOf('\n', i);
                if (i < 0) break;
                continue;
            }
            if (c == '/' && i + 1 < n && t[i + 1] == '*')
            {
                var end = t.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                continue;
            }
            if (c is '"' or '\'')
            {
                i++;
                while (i < n && t[i] != c && t[i] != '\n')
                    i += t[i] == '\\' ? 2 : 1;
                i++;
                continue;
            }
            if (char.IsAsciiLetter(c) || c == '_')
            {
                var start = i;
                while (i < n && (char.IsAsciiLetterOrDigit(t[i]) || t[i] == '_')) i++;
                r.Identifiers.Add(new IdentToken(start, i - start));
                continue;
            }
            if (char.IsAsciiDigit(c)) // 0x1F, 10UL, ...
            {
                while (i < n && (char.IsAsciiLetterOrDigit(t[i]) || t[i] == '_')) i++;
                continue;
            }

            if (c == '{')
            {
                if (depth++ == 0) blockStart = i;
            }
            else if (c == '}' && depth > 0)
            {
                if (--depth == 0) r.TopLevelBlocks.Add((blockStart, i + 1));
            }
            i++;
        }

        if (depth > 0 && blockStart >= 0)
            r.TopLevelBlocks.Add((blockStart, n));
        return r;
    }
    
    private static (int Start, int End) GetScope(ScanResult scan, int offset, int length)
    {
        var prevEnd = 0;
        foreach (var (_, close) in scan.TopLevelBlocks)
        {
            if (offset < close) return (prevEnd, close);
            prevEnd = close;
        }
        return (0, length);
    }

    private static bool IsMemberAccess(string t, int offset)
    {
        var i = offset - 1;
        while (i >= 0 && char.IsWhiteSpace(t[i])) i--;
        return i >= 0 && (t[i] == '.' || (t[i] == '>' && i > 0 && t[i - 1] == '-'));
    }

    private static bool IsFollowedByCall(string t, int end)
    {
        var i = end;
        while (i < t.Length && t[i] is ' ' or '\t') i++;
        return i < t.Length && t[i] == '(';
    }
}
