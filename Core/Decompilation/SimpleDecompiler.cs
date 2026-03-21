using System.Collections.Generic;
using System.Linq;

namespace Disassembler.Core.Decompilation;

public static class SimpleDecompiler
{
    public static string Decompile(IReadOnlyList<Instruction> instructions, string functionName)
    {
        if (instructions.Count == 0)
        {
            return $"void {DecompilerContext.SanitizeIdentifier(functionName)}() {{ }}";
        }

        var ordered = instructions.OrderBy(i => i.Address).ToList();
        var layout = MemoryLayoutAnalyzer.Analyze(ordered);

        var labelTargets = CollectLabelTargets(ordered);
        var writer = new CodeWriter();
        var callTracker = new SimpleCallTracker();
        CompareState? lastCompare = null;

        writer.WriteLine($"void {DecompilerContext.SanitizeIdentifier(functionName)}()");
        writer.OpenBlock();

        foreach (var decl in layout.GetDeclarations())
            writer.WriteLine(decl);

        var inLabelBlock = false;
        foreach (var inst in ordered)
        {
            if (labelTargets.Contains(inst.Address))
            {
                if (inLabelBlock)
                    writer.Unindent();
                writer.WriteLine($"loc_{inst.Address:X}:");
                writer.Indent();
                inLabelBlock = true;
            }

            if (inst.Mnemonic is "push" or "pop" or "nop")
                continue;

            if (inst.Mnemonic is "cmp" or "test")
            {
                lastCompare = new CompareState(inst.Mnemonic, inst.Operands);
                continue;
            }

            if (inst.Mnemonic.StartsWith("j") && inst.Mnemonic != "jmp")
            {
                var cond = BuildCondition(inst.Mnemonic, lastCompare);
                if (TryGetTargetAddress(inst, out var target))
                    writer.WriteLine($"if ({cond}) goto loc_{target:X};");
                continue;
            }

            if (inst.Mnemonic == "jmp")
            {
                if (TryGetTargetAddress(inst, out var target))
                    writer.WriteLine($"goto loc_{target:X};");
                continue;
            }

            if (inst.Mnemonic is "ret" or "retq")
            {
                writer.WriteLine("return;");
                continue;
            }

            if (inst.Mnemonic == "call")
            {
                var target = inst.Operands.Count > 0 ? FormatOperand(inst.Operands[0], layout) : "/*unknown*/";
                var args = callTracker.Collect();
                var argList = args.Count > 0 ? string.Join(", ", args) : string.Empty;
                writer.WriteLine($"{target}({argList});");
                continue;
            }

            if (TryEmitAssignment(inst, layout, callTracker, out var statement))
            {
                if (!string.IsNullOrWhiteSpace(statement))
                    writer.WriteLine(statement);
                continue;
            }
        }

        if (inLabelBlock)
            writer.Unindent();
        writer.CloseBlock();
        return writer.ToString();
    }

    private static HashSet<ulong> CollectLabelTargets(List<Instruction> instructions)
    {
        var targets = new HashSet<ulong>();
        foreach (var inst in instructions)
        {
            if (inst.Mnemonic.StartsWith("j") && inst.Operands.Count > 0)
            {
                if (TryGetTargetAddress(inst, out var target))
                    targets.Add(target);
            }
        }
        return targets;
    }

    private static bool TryGetTargetAddress(Instruction inst, out ulong address)
    {
        address = 0;
        if (inst.Operands.Count == 0) return false;
        var op = inst.Operands[0];
        switch (op)
        {
            case LabelOperand l:
                address = l.Address;
                return true;
            case ImmediateOperand i when i.Value > 0:
                address = (ulong)i.Value;
                return true;
            default:
                return false;
        }
    }

    private static string BuildCondition(string mnemonic, CompareState? compare)
    {
        if (compare == null || compare.Operands.Count < 2)
            return "/* cond */";

        var left = DecompilerContext.FormatOperandC(compare.Operands[0]);
        var right = DecompilerContext.FormatOperandC(compare.Operands[1]);
        var m = mnemonic.ToLowerInvariant();

        if (compare.IsTest)
        {
            return m switch
            {
                "je" or "jz" => $"(({left} & {right}) == 0)",
                "jne" or "jnz" => $"(({left} & {right}) != 0)",
                _ => "/* cond */"
            };
        }

        return m switch
        {
            "je" or "jz" => $"{left} == {right}",
            "jne" or "jnz" => $"{left} != {right}",
            "jl" or "jnge" => $"{left} < {right}",
            "jle" or "jng" => $"{left} <= {right}",
            "jg" or "jnle" => $"{left} > {right}",
            "jge" or "jnl" => $"{left} >= {right}",
            "jb" or "jnae" or "jc" => $"((ulong){left} < (ulong){right})",
            "jbe" or "jna" => $"((ulong){left} <= (ulong){right})",
            "ja" or "jnbe" => $"((ulong){left} > (ulong){right})",
            "jae" or "jnb" => $"((ulong){left} >= (ulong){right})",
            _ => "/* cond */"
        };
    }

    private static string FormatOperand(IOperand op, MemoryLayout layout)
    {
        if (op is MemoryOperand mem)
        {
            if (mem.Base == RegisterId.RBP || mem.Base == RegisterId.RSP)
            {
                if (mem.Displacement < 0)
                    return layout.GetLocal(mem.Displacement);
                if (mem.Displacement > 0)
                    return layout.GetArg(mem.Displacement);
            }
        }

        return DecompilerContext.FormatOperandC(op);
    }

    private static string FormatLeaOperand(IOperand op, MemoryLayout layout)
    {
        if (op is MemoryOperand mem)
        {
            if (mem.Base == RegisterId.RBP || mem.Base == RegisterId.RSP)
            {
                if (mem.Displacement < 0)
                    return $"&{layout.GetLocal(mem.Displacement)}";
                if (mem.Displacement > 0)
                    return $"&{layout.GetArg(mem.Displacement)}";
            }
        }

        return DecompilerContext.FormatLeaExpression(op);
    }

    private static bool TryEmitAssignment(
        Instruction inst,
        MemoryLayout layout,
        SimpleCallTracker callTracker,
        out string statement)
    {
        statement = string.Empty;
        var m = inst.Mnemonic;
        var ops = inst.Operands;

        if (ops.Count < 1) return false;

        if (m is "mov" or "movzx" or "movsx")
        {
            if (ops.Count < 2) return false;
            var dst = FormatOperand(ops[0], layout);
            var src = FormatOperand(ops[1], layout);
            TrackArgWrite(ops[0], src, callTracker);
            statement = $"{dst} = {src};";
            return true;
        }

        if (m == "lea")
        {
            if (ops.Count < 2) return false;
            var dst = FormatOperand(ops[0], layout);
            var src = FormatLeaOperand(ops[1], layout);
            TrackArgWrite(ops[0], src, callTracker);
            statement = $"{dst} = {src};";
            return true;
        }

        if (m is "add" or "sub" or "and" or "or" or "xor")
        {
            if (ops.Count < 2) return false;
            var dst = FormatOperand(ops[0], layout);
            var left = FormatOperand(ops[0], layout);
            var right = FormatOperand(ops[1], layout);
            var op = m switch
            {
                "add" => "+",
                "sub" => "-",
                "and" => "&",
                "or" => "|",
                "xor" => "^",
                _ => "+"
            };
            if (m == "xor" && AreSameOperand(ops[0], ops[1]))
                statement = $"{dst} = 0;";
            else
                statement = $"{dst} = {left} {op} {right};";
            TrackArgWrite(ops[0], statement.Split('=')[1].Trim().TrimEnd(';'), callTracker);
            return true;
        }

        if (m is "inc" or "dec")
        {
            var dst = FormatOperand(ops[0], layout);
            var left = FormatOperand(ops[0], layout);
            var op = m == "inc" ? "+" : "-";
            statement = $"{dst} = {left} {op} 1;";
            TrackArgWrite(ops[0], $"{left} {op} 1", callTracker);
            return true;
        }

        if (m is "shl" or "shr" or "sar")
        {
            if (ops.Count < 2) return false;
            var dst = FormatOperand(ops[0], layout);
            var left = FormatOperand(ops[0], layout);
            var right = FormatOperand(ops[1], layout);
            var op = m switch
            {
                "shl" => "<<",
                "shr" => ">>",
                "sar" => ">>",
                _ => ">>"
            };
            statement = $"{dst} = {left} {op} {right};";
            TrackArgWrite(ops[0], $"{left} {op} {right}", callTracker);
            return true;
        }

        if (m == "imul" && ops.Count >= 2)
        {
            var dst = FormatOperand(ops[0], layout);
            var left = FormatOperand(ops[0], layout);
            var right = FormatOperand(ops[1], layout);
            statement = $"{dst} = {left} * {right};";
            TrackArgWrite(ops[0], $"{left} * {right}", callTracker);
            return true;
        }

        if (m is "neg" or "not")
        {
            var dst = FormatOperand(ops[0], layout);
            var left = FormatOperand(ops[0], layout);
            var op = m == "neg" ? "-" : "~";
            statement = $"{dst} = {op}{left};";
            TrackArgWrite(ops[0], $"{op}{left}", callTracker);
            return true;
        }

        return false;
    }

    private static void TrackArgWrite(IOperand op, string expr, SimpleCallTracker tracker)
    {
        if (op is RegisterOperand reg)
            tracker.ObserveWrite(reg, expr);
    }

    private static bool AreSameOperand(IOperand a, IOperand b)
    {
        if (a.GetType() != b.GetType()) return false;

        return a switch
        {
            RegisterOperand ra when b is RegisterOperand rb =>
                ra.Register == rb.Register && ra.Size == rb.Size,
            ImmediateOperand ia when b is ImmediateOperand ib =>
                ia.Value == ib.Value,
            LabelOperand la when b is LabelOperand lb =>
                la.Address == lb.Address,
            MemoryOperand ma when b is MemoryOperand mb =>
                ma.Base == mb.Base &&
                ma.Index == mb.Index &&
                ma.Segment == mb.Segment &&
                ma.Scale == mb.Scale &&
                ma.Displacement == mb.Displacement,
            _ => false
        };
    }
}
