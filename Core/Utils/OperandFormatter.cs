using System;

namespace Revbro.Core.Utils;

using System.Text;

public static class OperandFormatter
{
    public static string Format(IAsmOperand op)
    {
        return op switch
        {
            RegisterOperand r => r.Name,
            ImmediateOperand i => FormatImmediate(i),
            MemoryOperand m => FormatMemory(m),
            LabelOperand l => FormatLabel(l),
            _ => "?"
        };
    }

    private static string FormatImmediate(ImmediateOperand i)
    {
        if (!string.IsNullOrWhiteSpace(i.ReferenceName))
            return i.ReferenceName;

        return i.Value < 0
            ? $"-0x{-i.Value:X}"
            : $"0x{i.Value:X}";
    }

    private static string FormatMemory(MemoryOperand m)
    {
        if (!string.IsNullOrWhiteSpace(m.ReferenceName) && m.Base == null && m.Index == null)
            return $"[{m.ReferenceName}]";

        var sb = new StringBuilder();

        if (m.Segment != null)
            sb.Append(m.Segment.Name.ToLower() + ":");

        sb.Append('[');
        var first = true;

        if (m.Base != null)
        {
            sb.Append(m.Base.Name.ToLower());
            first = false;
        }

        if (m.Index != null)
        {
            if (!first)
                sb.Append(" + ");

            sb.Append(m.Index.Name.ToLower());

            if (m.Scale != 1)
                sb.Append($"*{m.Scale}");

            first = false;
        }

        if (m.Displacement != 0)
        {
            if (!first)
                sb.Append(m.Displacement > 0 ? " + " : " - ");

            sb.Append($"0x{Math.Abs(m.Displacement):X}");
        }

        sb.Append(']');
        return sb.ToString();
    }

    private static string FormatLabel(LabelOperand l)
    {
        var name = !string.IsNullOrWhiteSpace(l.ReferenceName)
            ? l.ReferenceName
            : $"0x{l.Address:X}";

        return l.IsMemory ? $"[{name}]" : name;
    }
}
