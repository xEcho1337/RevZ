using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder.Steps;

namespace RevZ.RegressionTests;

internal static class SelectSimplification
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        foreach (var size in new byte[] { 1, 2, 4, 8 })
            foreach (var condition in new[] { 0L, 1L, -1L })
            {
                test($"Constant select preserves the selected value and width (size={size}, condition={condition})", () =>
                {
                    var fixture = Create(new Const(false, 1, condition), new Const(false, 8, 0x123456789),
                        new Const(false, 8, -1), size);
                    ConstantFolding.Run(fixture.Function);
                    assert(fixture.Return.Value is Const { Size: var actualSize } && actualSize == size,
                        "A constant select was retained or its result width changed.");
                    var actual = (Const)fixture.Return.Value!;
                    var expected = condition != 0 ? 0x123456789L : -1L;
                    var mask = size == 8 ? ulong.MaxValue : (1UL << (size * 8)) - 1;
                    assert(unchecked((ulong)actual.Immediate) == (unchecked((ulong)expected) & mask),
                        "The selected constant was not truncated to the destination width.");
                });
            }

        foreach (var condition in new[] { 0L, 1L })
        {
            test($"Constant select propagates the chosen variable and repairs uses (condition={condition})", () =>
            {
                var left = new NamedValue("left", 1, new IntType(false, 8));
                var right = new NamedValue("right", 1, new IntType(false, 8));
                var fixture = Create(new Const(false, 1, condition), left, right, 8);
                ConstantFolding.Run(fixture.Function);
                var chosen = condition == 0 ? right : left;
                assert(ReferenceEquals(fixture.Return.Value, chosen), "The selected variable was not propagated.");
                assert(chosen.UsedBy.Contains(fixture.Return)
                    && fixture.Select.Operands.All(value => !value.UsedBy.Contains(fixture.Select))
                    && fixture.Function.Blocks[0].Instructions.Count == 0,
                    "Removing the select left stale instruction or use-def links.");
            });
        }

        test("Dynamic select retains both alternatives", () =>
        {
            var fixture = Create(new NamedValue("condition", 1, new BooleanType()),
                new Const(false, 8, 1), new Const(false, 8, 2), 8);
            ConstantFolding.Run(fixture.Function);
            assert(ReferenceEquals(fixture.Return.Value, fixture.Select.Result)
                && fixture.Function.Blocks[0].Instructions.Count == 1, "A dynamic choice was folded.");
        });

        test("Constant select does not propagate a variable with a different width", () =>
        {
            var fixture = Create(new Const(false, 1, 1), new NamedValue("wide", 1, new IntType(false, 8)),
                new Const(false, 4, 0), 4);
            ConstantFolding.Run(fixture.Function);
            assert(ReferenceEquals(fixture.Return.Value, fixture.Select.Result), "The destination truncation was lost.");
        });
    }

    private static (Function Function, Select Select, Return Return) Create(Value condition, Value left, Value right, byte size)
    {
        var result = new NamedValue("selected", 1, new IntType(false, size));
        var select = new Select(result, condition, left, right);
        var terminal = new Return(result);
        var function = new Function("select", 0x1000)
        {
            Blocks = [new BasicBlock(0x1000, [], [(select, 0x1000)], (terminal, 0x1001))],
        };
        function.Values.AddRange([condition, left, right, result]);

        foreach (var operand in select.Operands)
            operand.UsedBy.Add(select);

        return (function, select, terminal);
    }
}
