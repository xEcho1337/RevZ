using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder.Steps;

namespace RevZ.RegressionTests;

internal static class ComparisonSimplification
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        foreach (var size in new byte[] { 1, 2, 4, 8 })
            foreach (var signed in new[] { false, true })
                foreach (var reversed in new[] { false, true })
                    foreach (var op in new[] { Comparison.Operand.Equal, Comparison.Operand.NotEqual })
                    {
                        test($"Subtraction zero comparison simplifies ({size}, signed={signed}, reversed={reversed}, {op})", () =>
                        {
                            var fixture = Create(size, size, size, size, op, signed, reversed);
                            AlgebraicSimplification.Run(fixture.Function);
                            var comparison = (Comparison)fixture.Function.Blocks[0].Instructions[1].Item1;
                            assert(ReferenceEquals(comparison.Lhs, reversed ? fixture.Subtraction.Rhs : fixture.Subtraction.Lhs)
                                && ReferenceEquals(comparison.Rhs, reversed ? fixture.Subtraction.Lhs : fixture.Subtraction.Rhs), "Comparison did not use the original operands.");
                            assert(ReferenceEquals(comparison.Result, fixture.Original.Result)
                                && comparison.Op == op && comparison.Signed == signed, "Comparison result or predicate changed.");
                            assert(!fixture.Subtraction.Result.UsedBy.Contains(comparison)
                                && comparison.Lhs.UsedBy.Contains(comparison), "Use-def links were not updated.");
                            DeadCodeElimination.Run(fixture.Function);
                            assert(!fixture.Function.Blocks[0].Instructions.Any(pair => pair.Item1 is BinaryOperation), "Dead subtraction was retained.");
                        });
                    }

        test("Subtraction comparison rejects truncation, widening and relational predicates", () =>
        {
            var cases = new[]
            {
                Create(8, 8, 4, 4), Create(4, 4, 8, 8), Create(8, 4, 8, 8), Create(8, 8, 8, 4),
                Create(8, 8, 8, 8, Comparison.Operand.Less),
                Create(8, 8, 8, 8, Comparison.Operand.GreaterEqual),
                Create(8, 8, 8, 8, zero: 1), Create(8, 8, 8, 8, pointer: true)
            };
            foreach (var fixture in cases)
            {
                var lhs = fixture.Original.Lhs;
                var rhs = fixture.Original.Rhs;
                AlgebraicSimplification.Run(fixture.Function);
                assert(ReferenceEquals(fixture.Original.Lhs, lhs) && ReferenceEquals(fixture.Original.Rhs, rhs),
                    "An unsafe comparison was rewritten.");
            }
        });

        test("Subtraction with another live consumer is preserved", () =>
        {
            var fixture = Create(8, 8, 8, 8);
            var store = new Store(new Const(false, 8, 0x1000), fixture.Subtraction.Result);
            fixture.Subtraction.Result.UsedBy.Add(store);
            fixture.Function.Blocks[0].Instructions.Add((store, 2));
            AlgebraicSimplification.Run(fixture.Function);
            DeadCodeElimination.Run(fixture.Function);
            assert(fixture.Function.Blocks[0].Instructions.Any(pair => ReferenceEquals(pair.Item1, fixture.Subtraction)),
                "A subtraction needed by another consumer was removed.");
        });
    }

    private sealed record Fixture(Function Function, BinaryOperation Subtraction, Comparison Original);

    private static Fixture Create(byte leftSize, byte rightSize, byte resultSize, byte zeroSize,
        Comparison.Operand op = Comparison.Operand.NotEqual, bool signed = false, bool reversed = false,
        long zero = 0, bool pointer = false)
    {
        var left = new NamedValue("a", 1, pointer ? new PointerType(new IntType(false, 1), leftSize) : new IntType(signed, leftSize));
        var right = new NamedValue("b", 1, new IntType(signed, rightSize));
        var result = new NamedValue("difference", 1, new IntType(signed, resultSize));
        var subtraction = new BinaryOperation(BinaryOperation.Operator.Sub, result, left, right);
        var constant = new Const(signed, zeroSize, zero);
        var comparison = new Comparison(new NamedValue("condition", 1, new BooleanType()),
            reversed ? constant : result, reversed ? result : constant, op, signed);
        foreach (var operand in subtraction.Operands)
            operand.UsedBy.Add(subtraction);
        foreach (var operand in comparison.Operands)
            operand.UsedBy.Add(comparison);
        var function = new Function("compare", 0);
        function.Values.AddRange([left, right, result, comparison.Result]);
        function.Blocks.Add(new BasicBlock(0, [], [(subtraction, 0), (comparison, 1)], (new Return(comparison.Result), 2)));
        return new Fixture(function, subtraction, comparison);
    }
}
