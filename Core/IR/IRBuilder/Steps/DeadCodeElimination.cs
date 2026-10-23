using System.Collections.Generic;
using System.Linq;

namespace Revbro.Core.IR.IRBuilder.Steps;

public static class DeadCodeElimination
{
    public static void Run(Function function)
    {
        var definitions = function.Blocks
            .SelectMany(block => block.Instructions)
            .Select(pair => pair.Item1)
            .OfType<InstructionValue>()
            .ToDictionary(instruction => instruction.Result);

        foreach (var block in function.Blocks)
        {
            List<int> indiciesToRemove = [];

            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                if (block.Instructions[i].Item1 is not InstructionValue instr)
                    continue;

                if (instr.Result.UsedBy.Count != 0
                    || instr.HasSideEffects
                    || IsReferencedByInlineValue(instr.Result, function, definitions))
                    continue;

                foreach (var op in instr.Operands)
                    op.UsedBy.Remove(instr);

                function.Values.Remove(instr.Result);
                block.Instructions.RemoveAt(i);
            }

            indiciesToRemove.Sort();
            indiciesToRemove.Reverse();

            foreach (var i in indiciesToRemove)
                block.Instructions.RemoveAt(i);
        }
    }

    private static bool IsReferencedByInlineValue(
        Value value,
        Function function,
        Dictionary<NamedValue, InstructionValue> definitions)
    {
        foreach (var block in function.Blocks)
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                foreach (var operand in instruction.Operands)
                {
                    if (operand is InlineLoadValue inline
                        && References(inline.Address, value, definitions, []))
                        return true;

                    if (operand is InlineCallValue call
                        && call.Call.Operands.Any(callOperand =>
                            References(callOperand, value, definitions, [])))
                        return true;
                }
            }
        }

        return false;
    }

    private static bool References(
        Value current,
        Value target,
        Dictionary<NamedValue, InstructionValue> definitions,
        HashSet<NamedValue> visited)
    {
        if (ReferenceEquals(current, target))
            return true;

        if (current is not NamedValue named || !visited.Add(named)
            || !definitions.TryGetValue(named, out var definition))
            return false;

        return definition.Operands.Any(operand => References(operand, target, definitions, visited));
    }
}

