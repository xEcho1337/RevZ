using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RevZ.Rename;

public static class RenameSuggestions
{
    private const int MaxSuggestions = 6;

    private static readonly Regex AutoName = new(@"^(FUN|sub|SUB|thunk_FUN|func)_[0-9A-Fa-f]+$");

    private static readonly Dictionary<string, string[]> KnownCalls = new(StringComparer.Ordinal)
    {
        ["malloc"] = ["buffer", "buf"], ["calloc"] = ["buffer", "buf"], ["realloc"] = ["buffer"],
        ["strlen"] = ["len", "length"], ["fopen"] = ["fp", "file"], ["open"] = ["fd"],
        ["socket"] = ["sockfd", "sock"], ["accept"] = ["client_fd"], ["read"] = ["bytes_read", "n"],
        ["recv"] = ["bytes_received", "n"], ["write"] = ["bytes_written"], ["send"] = ["bytes_sent"],
        ["getenv"] = ["env_value"], ["strdup"] = ["copy"], ["fgets"] = ["line"],
        ["atoi"] = ["number", "value"], ["strtol"] = ["number", "value"],
        ["strcmp"] = ["cmp", "result"], ["memcmp"] = ["cmp"], ["fork"] = ["pid"], ["time"] = ["now"]
    };

    private static readonly Dictionary<string, string[]> RegisterHints = new(StringComparer.Ordinal)
    {
        ["rbp"] = ["frame_ptr", "saved_rbp"], ["ebp"] = ["frame_ptr", "saved_ebp"],
        ["rsp"] = ["stack_ptr"], ["esp"] = ["stack_ptr"],
        ["rax"] = ["result", "ret"], ["eax"] = ["result", "ret"],
        ["rdi"] = ["arg1"], ["edi"] = ["arg1"],
        ["rsi"] = ["arg2"], ["esi"] = ["arg2"],
        ["rdx"] = ["arg3"], ["edx"] = ["arg3"],
        ["rcx"] = ["arg4"], ["ecx"] = ["arg4"],
        ["r8"] = ["arg5"], ["r9"] = ["arg6"]
    };

    private static readonly (string Call, string[] Names)[] FunctionCallHints =
    [
        ("socket", ["create_socket", "connect_to_server"]),
        ("connect", ["connect_to_server"]),
        ("fopen", ["open_file", "read_file"]),
        ("malloc", ["alloc_buffer", "create_buffer"]),
        ("calloc", ["alloc_buffer"]),
        ("strcmp", ["check_input", "compare_strings"]),
        ("strncmp", ["check_input"]),
        ("memcmp", ["check_input"]),
        ("system", ["run_command"]),
        ("execve", ["run_command"]),
        ("fork", ["spawn_process"]),
        ("signal", ["setup_signals"]),
        ("setvbuf", ["setup_io", "init_buffers"]),
        ("alarm", ["setup_timeout"]),
        ("ptrace", ["anti_debug", "check_debugger"]),
        ("printf", ["print_message"]),
        ("puts", ["print_message"])
    ];

    private static readonly (Regex Text, string[] Names)[] FunctionStringHints =
    [
        (new Regex("pass(word)?", RegexOptions.IgnoreCase), ["check_password", "verify_password"]),
        (new Regex(@"flag|ctf\{", RegexOptions.IgnoreCase), ["check_flag", "print_flag"]),
        (new Regex("licen[sc]e|serial", RegexOptions.IgnoreCase), ["check_license", "validate_serial"]),
        (new Regex("usage", RegexOptions.IgnoreCase), ["print_usage", "usage"]),
        (new Regex("menu|choice|option", RegexOptions.IgnoreCase), ["show_menu", "print_menu"])
    ];

    private static readonly (Regex Type, string[] Names)[] TypeHints =
    [
        (new Regex(@"^(const )?char\*$"), ["str", "buffer", "name"]),
        (new Regex(@"^(const )?char\*\*$"), ["strings", "argv"]),
        (new Regex(@"^FILE\*$"), ["fp", "file"]),
        (new Regex(@"^s?size_t$"), ["size", "len"]),
        (new Regex(@"^bool$"), ["found", "ok"]),
        (new Regex(@"^((un)?signed )?(u?int|u?long|u?short|uchar|byte|word|dword|qword|u?longlong|undefined\d*|u?int\d+_t|__u?int\d+|BYTE|WORD|DWORD|QWORD|_[A-Z]+)$"),
            ["value", "count", "flags"]),
        (new Regex(@"\*$"), ["ptr"]),
        (new Regex(@"^((un)?signed )?(u?int|u?long|u?short|uchar|byte|word|dword|qword|u?longlong|undefined\d*|_?unknown\d*|u?int\d+_t|__u?int\d+|BYTE|WORD|DWORD|QWORD|_[A-Z]+)$"),
            ["value", "count", "flags"]),
    ];

    private static readonly HashSet<string> Verbs = new(StringComparer.Ordinal)
    {
        "get", "create", "new", "make", "alloc", "allocate", "read", "load", "find",
        "build", "compute", "calc", "init", "parse", "open", "fetch"
    };

    private static readonly HashSet<string> StatementKeywords = new(StringComparer.Ordinal)
    {
        "return", "goto", "else", "case", "do", "break", "continue", "sizeof", "if", "while"
    };

    public static IReadOnlyList<string> For(RenameTarget target, string text)
    {
        var scope = text[target.ScopeStart..target.ScopeEnd];
        var name = Regex.Escape(target.Name);
        var candidates = new List<string>();

        // Variable name matches a register: "rbp" -> frame_ptr, saved_rbp
        if (RegisterHints.TryGetValue(target.Name, out var ownHints))
            candidates.AddRange(ownHints);

        var copy = Regex.Match(scope, $@"\b{name}\s*=\s*(?:\([^()]*\)\s*)?(?<src>[A-Za-z_]\w*)\s*;");
        if (copy.Success && RegisterHints.TryGetValue(copy.Groups["src"].Value, out var srcHints))
            candidates.AddRange(srcHints);

        if (Regex.IsMatch(scope, $@"\bfor\s*\(\s*{name}\s*="))
            candidates.AddRange(["i", "j", "k", "idx"]);

        var call = Regex.Match(scope, $@"\b{name}\s*=\s*(?:\([^()]*\)\s*)?(?<fn>[A-Za-z_]\w*)\s*\(");
        if (call.Success)
        {
            var fn = call.Groups["fn"].Value;
            if (KnownCalls.TryGetValue(fn, out var known))
                candidates.AddRange(known);
            else if (!AutoName.IsMatch(fn))
                candidates.AddRange(NamesFrom(fn, dropVerb: true));
            candidates.Add("result");
        }

        if (FindDeclaredType(scope, name) is { } type)
        {
            foreach (var (pattern, names) in TypeHints)
            {
                if (!pattern.IsMatch(type)) continue;
                candidates.AddRange(names);
                break;
            }

            var structType = Regex.Match(type, @"^(?:const )?struct (?<n>\w+)");
            if (structType.Success)
                candidates.AddRange(NamesFrom(Regex.Replace(structType.Groups["n"].Value, @"_[ts]$", ""),
                    dropVerb: false));
        }

        return Finalize(candidates, target);
    }

    public static IReadOnlyList<string> ForFunction(RenameTarget target, string? body)
    {
        var candidates = new List<string>();
        if (string.IsNullOrEmpty(body))
            return candidates;

        var calls = Regex.Matches(body, @"\b([A-Za-z_]\w*)\s*\(")
            .Select(m => m.Groups[1].Value)
            .Where(c => c != target.Name && !CIdentifierScanner.IsReserved(c)
                                         && c is not ("if" or "while" or "for" or "switch" or "return"))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var strings = string.Join(' ', Regex.Matches(body, "\"(?:\\\\.|[^\"\\\\])*\"").Select(m => m.Value));
        foreach (var (pattern, names) in FunctionStringHints)
            if (pattern.IsMatch(strings))
                candidates.AddRange(names);

        if (calls.Count == 1 && !AutoName.IsMatch(calls[0]))
            candidates.AddRange([$"{calls[0]}_wrapper", $"call_{calls[0]}"]);

        foreach (var (call, names) in FunctionCallHints)
            if (calls.Contains(call))
                candidates.AddRange(names);

        return Finalize(candidates, target);
    }

    private static string? FindDeclaredType(string scope, string name)
    {
        foreach (Match m in Regex.Matches(scope,
                     $@"^[ \t]*(?<type>[A-Za-z_][\w \t]*?[ \t*]+)\b{name}\b\s*(?:\[[^\]]*\])?\s*[;=]",
                     RegexOptions.Multiline))
        {
            var type = Normalize(m.Groups["type"].Value);
            if (!StatementKeywords.Contains(type.Split(' ')[0]))
                return type;
        }

        var brace = scope.IndexOf('{');
        var signature = brace < 0 ? scope : scope[..brace];
        var p = Regex.Match(signature, $@"[(,]\s*(?<type>[A-Za-z_][\w \t]*?[ \t*]+)\b{name}\s*(?=[,)])");
        return p.Success ? Normalize(p.Groups["type"].Value) : null;
    }

    private static List<string> Finalize(IEnumerable<string> candidates, RenameTarget target) =>
        candidates
            .Where(n => n != target.Name
                        && CIdentifierScanner.IsValidIdentifier(n)
                        && !target.ScopeIdentifiers.Contains(n))
            .Distinct(StringComparer.Ordinal)
            .Take(MaxSuggestions)
            .ToList();

    private static string Normalize(string type) =>
        Regex.Replace(Regex.Replace(type.Trim(), @"\s+", " "), @"\s*\*", "*");

    private static IEnumerable<string> NamesFrom(string identifier, bool dropVerb)
    {
        var words = Regex.Matches(identifier, @"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+")
            .Select(m => m.Value.ToLowerInvariant())
            .ToList();

        if (dropVerb && words.Count > 1 && Verbs.Contains(words[0])) words.RemoveAt(0);

        for (var i = 0; i < words.Count; i++)
            if (!char.IsAsciiDigit(words[i][0]))
                yield return string.Join('_', words.Skip(i));
    }
}