using RevZ.Core.AST.ASTBuilder;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder.Steps;

namespace RevZ.RegressionTests;

internal static class ControlFlowGraphs
{
    private static Const Number(int n) => new(false, 8, n);

    public static void Run(Action<string, Action> test, Action<bool, string> assert, bool extended)
    {
        test("Folding a taken external branch preserves the jump", () =>
        {
            var target = new TargetAbsolute(Number(0x7000));
            var block = new BasicBlock(0x1000, [], [], (new CBranch(Number(1), target, null, null), 0x1000));
            var function = new Function("tail", 0x1000) { Blocks = [block] };
            ControlFlowSimplification.Run(function);
            assert(block.Terminator.Item1 is Branch jump && ReferenceEquals(jump.Target, target)
                && jump.BlockTarget == null, "Lost the destination of the external transfer.");
        });

        test("Structured AST follows the CFG across small cyclic and acyclic layouts", () =>
        {
            const int count = 6;
            var random = new Random(1980);
            var layouts = extended ? 2000 : 160;
            for (var layout = 0; layout < layouts; layout++)
            {
                var function = new Function($"cfg{layout}", 0);
                var edges = new (int Left, int Right)[count];
                var type = new IntType(false, 8);
                for (var i = 0; i < count; i++)
                {
                    var value = new NamedValue($"mark{i}", 1, type);
                    function.Blocks.Add(new BasicBlock((ulong)i, [], [(new Syscall(value, [Number(i)]), (ulong)i)],
                        (new Return(Number(i)), (ulong)i)));
                }

                for (var i = 0; i < count - 1; i++)
                {
                    // Include unusual physical orders, self-edges, and multiple loop entries/exits.
                    var left = random.Next(count);
                    var right = random.Next(3) == 0 ? left : random.Next(count);
                    edges[i] = (left, right);
                    var target = new TargetAbsolute(Number(left));
                    var condition = new NamedValue($"p{i}", 1, type);
                    function.Parameters = function.Parameters.Add((type, condition.Name));
                    function.Blocks[i].Terminator = (left == right
                        ? new Branch(target, function.Blocks[left])
                        : new CBranch(condition, target, function.Blocks[left], function.Blocks[right]), (ulong)i);
                }

                new ControlFlowGraphBuilder([function]).RebuildLoops();
                var module = new Module([]);
                module.Add(function);
                var ast = new AstBuilder(module).Build().GetFunctionNode(function.Name)!;
                for (var mask = 0; mask < 1 << (count - 1); mask++)
                {
                    const int limit = 16;
                    var expected = new List<long>();
                    var pc = 0;
                    while (true)
                    {
                        expected.Add(pc);
                        if (pc == count - 1 || expected.Count == limit)
                            break;
                        pc = (mask & 1 << pc) != 0 ? edges[pc].Left : edges[pc].Right;
                    }

                    var parameters = Enumerable.Range(0, count - 1)
                        .ToDictionary(i => $"p{i}", i => (long)(mask >> i & 1));
                    var actual = new AstExecution(ast.Body, parameters: parameters, callLimit: limit);
                    assert(actual.Syscalls.Select(args => args[0]).SequenceEqual(expected)
                        && actual.ReturnValue == (expected.Count < limit ? (long?)pc : null),
                        $"Layout {layout}, mask {mask}, edges [{string.Join(", ", edges)}]: expected [{string.Join(",", expected)}], got [{string.Join(",", actual.Syscalls.Select(args => args[0]))}].");
                }
            }
        });
    }
}
