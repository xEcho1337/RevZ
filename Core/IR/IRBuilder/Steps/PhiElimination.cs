using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace RevZ.Core.IR.IRBuilder.Steps;

public static class PhiElimination
{
    public static void Run(IReadOnlyList<Function> functions)
    {
        Parallel.ForEach(functions, function => Run(function));
    }

    private static void Run(Function function)
    {
        var incoming = BuildIncomingEdges(function);
        SimplifyPhis(function, incoming);

        foreach (var block in function.Blocks.ToArray())
        {
            var phis = block.Instructions
                .Where(pair => pair.Item1 is Phi)
                .Select(pair => (Phi)pair.Item1)
                .ToArray();

            foreach (var phi in phis)
            {
                var phiPair = block.Instructions.First(pair => ReferenceEquals(pair.Item1, phi));
                var predecessors = incoming.GetValueOrDefault(block) ?? [];
                var inputs = predecessors
                    .Select(predecessor => FindInput(phi, predecessor))
                    .Where(input => input != null)
                    .Cast<Value>()
                    .ToArray();

                // A value with no consumers cannot affect the decompiled program.
                if (phi.Result.UsedBy.Count == 0)
                {
                    RemovePhi(function, block, phi);
                    continue;
                }

                // If all real incoming edges carry the same value, the merge is
                // redundant and can be replaced without introducing a temporary.
                if (inputs.Length == predecessors.Count
                    && inputs.Length > 0
                    && inputs.Distinct().Count() == 1)
                {
                    ReplaceUses(phi.Result, inputs[0]);
                    RemovePhi(function, block, phi);
                    continue;
                }

                // A malformed/unreachable merge should not leak an SSA-only name
                // into the AST. Keep the first available value as a conservative
                // fallback; reachable blocks normally always have an input above.
                if (inputs.Length == 0)
                {
                    var fallback = phi.Inputs.FirstOrDefault();
                    if (fallback != null)
                        ReplaceUses(phi.Result, fallback);

                    RemovePhi(function, block, phi);

                    continue;
                }

                phi.Result.Name = GetReadableName(phi.Result.Name);
                var fallbackInput = phi.Inputs.FirstOrDefault();
                foreach (var predecessor in predecessors)
                {
                    var input = FindInput(phi, predecessor) ?? fallbackInput;
                    if (input == null)
                        continue;

                    predecessor.Instructions.Add((
                        new Copy(phi.Result, input),
                        phiPair.Item2
                    ));
                }

                RemovePhi(function, block, phi, false);
            }
        }
    }

    private static void SimplifyPhis(Function function, Dictionary<BasicBlock, List<BasicBlock>> incoming)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var block in function.Blocks)
            foreach (var phi in block.Instructions.Select(pair => pair.Item1).OfType<Phi>().ToArray())
            {
                var predecessors = incoming[block];
                var inputs = predecessors.Select(predecessor => FindInput(phi, predecessor)).ToArray();
                if (inputs.Length == 0 || inputs.Any(input => input == null))
                    continue;

                var distinct = inputs.Where(input => !ReferenceEquals(input, phi.Result)).Distinct().ToArray();
                if (distinct.Length != 1)
                    continue;

                ReplaceUses(phi.Result, distinct[0]!);
                RemovePhi(function, block, phi);
                changed = true;
            }
        }
    }

    private static Dictionary<BasicBlock, List<BasicBlock>> BuildIncomingEdges(Function function)
    {
        var result = function.Blocks.ToDictionary(block => block, _ => new List<BasicBlock>());

        foreach (var block in function.Blocks)
        {
            switch (block.Terminator.Item1)
            {
                case Branch { BlockTarget: { } target }:
                    AddEdge(result, block, target);
                    break;

                case CBranch { TrueTarget: { } trueTarget, FalseTarget: { } falseTarget }:
                    AddEdge(result, block, trueTarget);
                    AddEdge(result, block, falseTarget);
                    break;

                case CBranch { TrueTarget: { } trueTarget }:
                    AddEdge(result, block, trueTarget);
                    break;

                case CBranch { FalseTarget: { } falseTarget }:
                    AddEdge(result, block, falseTarget);
                    break;
            }
        }

        return result;
    }

    private static void AddEdge(
        Dictionary<BasicBlock, List<BasicBlock>> incoming,
        BasicBlock source,
        BasicBlock target)
    {
        if (incoming.TryGetValue(target, out var predecessors) && !predecessors.Contains(source))
            predecessors.Add(source);
    }

    private static Value? FindInput(Phi phi, BasicBlock predecessor)
    {
        for (var index = 0; index < phi.Blocks.Length; index++)
        {
            if (ReferenceEquals(phi.Blocks[index], predecessor))
                return phi.Inputs[index];
        }

        return null;
    }

    private static string GetReadableName(string name)
        => name.StartsWith("phi_", StringComparison.Ordinal)
            ? name[4..]
            : name;

    private static void ReplaceUses(Value oldValue, Value newValue)
    {
        foreach (var user in oldValue.UsedBy.ToArray())
            user.UpdateOperand(oldValue, newValue);
    }

    private static void RemovePhi(
        Function function,
        BasicBlock block,
        Phi phi,
        bool removeValue = true)
    {
        foreach (var input in phi.Inputs)
            input.UsedBy.Remove(phi);

        if (removeValue)
            function.Values.Remove(phi.Result);
        var index = block.Instructions.FindIndex(pair => ReferenceEquals(pair.Item1, phi));
        if (index >= 0)
            block.Instructions.RemoveAt(index);
    }
}
