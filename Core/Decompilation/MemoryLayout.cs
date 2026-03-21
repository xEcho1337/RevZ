using System.Collections.Generic;
using System.Linq;

namespace Disassembler.Core.Decompilation;

public sealed class MemoryLayout
{
    private readonly Dictionary<long, string> _locals = new();
    private readonly Dictionary<long, string> _args = new();
    private readonly HashSet<string> _declared = new();

    public long? CanaryOffset { get; set; }

    public string GetLocal(long displacement)
    {
        if (_locals.TryGetValue(displacement, out var name))
            return name;

        var abs = System.Math.Abs(displacement);
        name = $"local_{abs}";
        _locals[displacement] = name;
        return name;
    }

    public string GetArg(long displacement)
    {
        if (_args.TryGetValue(displacement, out var name))
            return name;

        name = $"arg_{displacement}";
        _args[displacement] = name;
        return name;
    }

    public void RegisterName(string name)
    {
        if (!string.IsNullOrWhiteSpace(name))
            _declared.Add(name);
    }

    public List<string> GetDeclarations()
    {
        var list = new List<string>();

        if (CanaryOffset.HasValue)
        {
            var name = GetLocal(CanaryOffset.Value);
            list.Add($"long {name}; // stack canary");
        }

        foreach (var name in _locals.Values.OrderBy(v => v))
        {
            if (_declared.Contains(name)) continue;
            list.Add($"long {name};");
        }

        foreach (var name in _args.Values.OrderBy(v => v))
        {
            if (_declared.Contains(name)) continue;
            list.Add($"long {name};");
        }

        return list;
    }
}
