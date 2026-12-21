using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder.Steps;

namespace RevZ.RegressionTests;

internal static class AliasSimplification
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        foreach (var signed in new bool?[] { null, true, false })
            foreach (var op in new[] { Comparison.Operand.Equal, Comparison.Operand.NotEqual })
            {
                test($"Zero test eliminates a same-width register alias (signed={signed}, {op})", () =>
                {
                    var fixture = Create(signed, op);
                    AlgebraicSimplification.Run(fixture.Function);
                    assert(ReferenceEquals(fixture.Comparison.Lhs, fixture.Input)
                        && fixture.Function.Blocks[0].Instructions.Count == 1,
                        "An equality-only alias changed the type of its signed source instead of disappearing.");
                    assert(fixture.Input.UsedBy.Contains(fixture.Comparison)
                        && fixture.Alias.UsedBy.Count == 0, "The eliminated alias left stale uses.");
                });
            }

        foreach (var scenario in new[] { "unsigned comparison", "widening", "partial mask" })
        {
            test($"Alias elimination preserves {scenario}", () =>
            {
                var fixture = Create(true, scenario == "unsigned comparison" ? Comparison.Operand.Less : Comparison.Operand.Equal,
                    scenario == "partial mask" ? 0xFFFF : 0xFFFFFFFF);
                if (scenario == "widening")
                {
                    var extension = new ZeroExtend(new NamedValue("wide", 1, new IntType(false, 8)), fixture.Alias, 8);
                    fixture.Alias.UsedBy.Add(extension);
                    fixture.Function.Blocks[0].Instructions.Add((extension, 0x1004));
                }
                AlgebraicSimplification.Run(fixture.Function);
                assert(fixture.Function.Blocks[0].Instructions.Any(pair => pair.Item1 is BinaryOperation operation
                    && ReferenceEquals(operation.Result, fixture.Alias)), "A required conversion or mask was removed.");
            });
        }
    }

    private static (Function Function, NamedValue Input, NamedValue Alias, Comparison Comparison) Create(
        bool? signed, Comparison.Operand op, long bits = 0xFFFFFFFF)
    {
        var input = new NamedValue("call", 1, new IntType(signed, 4));
        var alias = new NamedValue("alias", 1, new IntType(false, 4));
        var masked = new BinaryOperation(BinaryOperation.Operator.And, alias, input, new Const(false, 8, bits));
        var tested = new BinaryOperation(BinaryOperation.Operator.And,
            new NamedValue("test", 1, new UnknownType(8)), alias, alias);
        var comparison = new Comparison(new NamedValue("cmp", 1, new BooleanType()), tested.Result,
            new Const(false, 8, 0), op, false);
        Instruction[] instructions = [masked, tested, comparison];
        foreach (var instruction in instructions)
            foreach (var operand in instruction.Operands)
                operand.UsedBy.Add(instruction);

        var function = new Function("alias_test", 0x1000)
        {
            Blocks = [new BasicBlock(0x1000, [], instructions.Select((instruction, index) => (instruction, 0x1000UL + (ulong)index)).ToList(),
                (new Return(comparison.Result), 0x1003))],
            Values = [input, alias, tested.Result, comparison.Result]
        };
        return (function, input, alias, comparison);
    }
}
