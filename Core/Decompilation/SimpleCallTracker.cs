using System.Collections.Generic;

namespace Disassembler.Core.Decompilation;

public sealed class SimpleCallTracker
{
    private readonly Dictionary<string, string> _args = new();
    private readonly Dictionary<string, bool> _written = new();

    public void ObserveWrite(RegisterOperand reg, string expr)
    {
        var name = reg.Register.ToString().ToLowerInvariant();
        _written[name] = true;
        _args[name] = expr;
    }

    public List<string> Collect()
    {
        var list = new List<string>();
        var regs = DecompilerContext.GetArgRegisters();
        var lastIndex = -1;

        for (var i = 0; i < regs.Count; i++)
        {
            if (_written.TryGetValue(regs[i], out var w) && w)
                lastIndex = i;
        }

        if (lastIndex < 0)
        {
            _written.Clear();
            return list;
        }

        for (var i = 0; i <= lastIndex; i++)
        {
            if (_args.TryGetValue(regs[i], out var value))
                list.Add(value);
            else
                list.Add(regs[i]);
        }

        _written.Clear();
        return list;
    }
}
