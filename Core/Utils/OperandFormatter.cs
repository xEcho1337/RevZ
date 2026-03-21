using System;

namespace Disassembler.Core.Utils;

using System.Text;

public static class OperandFormatter
{
    public static string Format(IOperand op)
    {
        return op switch
        {
            RegisterOperand r => FormatRegister(r),
            ImmediateOperand i => FormatImmediate(i),
            MemoryOperand m => FormatMemory(m),
            LabelOperand l => FormatLabel(l),
            _ => "?"
        };
    }

    private static string FormatRegister(RegisterOperand r)
    {
        return (r.Register, r.Size) switch
        {
            (RegisterId.RAX, 64) => "rax",
            (RegisterId.RAX, 32) => "eax",
            (RegisterId.RAX, 16) => "ax",
            (RegisterId.RAX, 8)  => "al",

            (RegisterId.RBX, 64) => "rbx",
            (RegisterId.RBX, 32) => "ebx",
            (RegisterId.RBX, 16) => "bx",
            (RegisterId.RBX, 8)  => "bl",

            (RegisterId.RCX, 64) => "rcx",
            (RegisterId.RCX, 32) => "ecx",
            (RegisterId.RCX, 16) => "cx",
            (RegisterId.RCX, 8)  => "cl",

            (RegisterId.RDX, 64) => "rdx",
            (RegisterId.RDX, 32) => "edx",
            (RegisterId.RDX, 16) => "dx",
            (RegisterId.RDX, 8)  => "dl",

            _ => r.Register.ToString().ToLower()
        };
    }

    private static string FormatImmediate(ImmediateOperand i)
    {
        if (!string.IsNullOrWhiteSpace(i.ReferenceName))
            return i.ReferenceName!;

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
        {
            sb.Append(m.Segment.ToString()?.ToLower() + ":");
        }
        
        sb.Append('[');
        var first = true;
        
        if (m.Base != null)
        {
            sb.Append(m.Base.ToString()!.ToLower());
            first = false;
        }

        if (m.Index != null)
        {
            if (!first) sb.Append(" + ");
            
            sb.Append(m.Index.ToString()!.ToLower());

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
            ? l.ReferenceName!
            : $"0x{l.Address:X}";

        return l.IsMemory ? $"[{name}]" : name;
    }
}
