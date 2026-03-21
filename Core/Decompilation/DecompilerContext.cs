using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Disassembler.Core.Utils;

namespace Disassembler.Core.Decompilation;

public static class DecompilerContext
{
    private static readonly string[] ArgRegs = ["rdi", "rsi", "rdx", "rcx", "r8", "r9"];

    public static IReadOnlyList<string> GetArgRegisters() => ArgRegs;

    public static string FormatImmediate(long value)
    {
        return value.ToString();
    }

    public static string FormatOperandC(IOperand op)
    {
        return op switch
        {
            RegisterOperand r => OperandFormatter.Format(r),
            ImmediateOperand i => !string.IsNullOrWhiteSpace(i.ReferenceName) ? i.ReferenceName! : FormatImmediate(i.Value),
            LabelOperand l => !string.IsNullOrWhiteSpace(l.ReferenceName) ? l.ReferenceName! : $"0x{l.Address:X}",
            MemoryOperand m => FormatMemoryOperand(m),
            _ => "/* op */"
        };
    }

    public static string FormatOperandCLValue(IOperand op)
    {
        if (op is MemoryOperand mem)
        {
            if (!string.IsNullOrWhiteSpace(mem.ReferenceName) && mem.Base == null && mem.Index == null)
                return mem.ReferenceName!;
            return $"*({FormatMemoryAddress(mem)})";
        }

        if (op is LabelOperand lbl && !string.IsNullOrWhiteSpace(lbl.ReferenceName))
            return lbl.ReferenceName!;

        return FormatOperandC(op);
    }

    public static string FormatMemoryOperand(MemoryOperand m)
    {
        if (!string.IsNullOrWhiteSpace(m.ReferenceName) && m.Base == null && m.Index == null)
            return m.ReferenceName!;

        var address = FormatMemoryAddress(m);
        if (address == "0" && !string.IsNullOrWhiteSpace(m.ReferenceName))
            return m.ReferenceName!;
        return $"*({address})";
    }

    public static string FormatMemoryAddress(MemoryOperand m)
    {
        var parts = new List<string>();

        if (m.Base != null)
            parts.Add(m.Base.ToString()!.ToLowerInvariant());

        if (m.Index != null)
        {
            var index = m.Index.ToString()!.ToLowerInvariant();
            if (m.Scale != 1)
                index = $"{index} * {m.Scale}";
            parts.Add(index);
        }

        var hasBase = parts.Count > 0;
        var expr = hasBase ? string.Join(" + ", parts) : string.Empty;

        if (m.Displacement != 0 || !hasBase)
        {
            var disp = FormatImmediate(Math.Abs(m.Displacement));
            if (!hasBase)
                return m.Displacement >= 0 ? disp : $"-{disp}";

            expr = m.Displacement > 0 ? $"{expr} + {disp}" : $"{expr} - {disp}";
        }

        return expr;
    }

    public static string FormatLeaExpression(IOperand op)
    {
        if (op is LabelOperand lbl)
            return FormatOperandC(lbl);

        if (op is MemoryOperand mem)
        {
            if (!string.IsNullOrWhiteSpace(mem.ReferenceName) && mem.Base == null && mem.Index == null)
                return $"&{mem.ReferenceName}";

            return FormatMemoryAddress(mem);
        }

        return FormatOperandC(op);
    }

    public static string SanitizeIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "sub";
        var sb = new StringBuilder();
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_') sb.Append(ch);
            else sb.Append('_');
        }
        if (char.IsDigit(sb[0])) sb.Insert(0, "sub_");
        return sb.ToString();
    }

    public static bool IsSimpleIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return value.All(c => char.IsLetterOrDigit(c) || c == '_');
    }
}
