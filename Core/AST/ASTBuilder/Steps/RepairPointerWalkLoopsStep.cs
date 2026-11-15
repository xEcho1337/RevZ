using System.Linq;
using System.Collections.Immutable;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class RepairPointerWalkLoopsStep : IAstStep
{
    public void Run(AstFunctionContext context)
        => context.Body = RepairPointerWalkLoops(context.Body);

    private static BlockNode RepairPointerWalkLoops(BlockNode block)
    {
        var nodes = block.Nodes.Select(node => node switch
        {
            WhileStmtNode loop => RepairPointerWalkLoop(loop),
            IfStmtNode statement => statement with
            {
                True = statement.True is BlockNode t ? RepairPointerWalkLoops(t) : statement.True,
                False = statement.False is BlockNode f ? RepairPointerWalkLoops(f) : statement.False,
            },
            _ => node,
        }).ToImmutableArray();
        return block with { Nodes = nodes };
    }

    private static WhileStmtNode RepairPointerWalkLoop(WhileStmtNode loop)
    {
        var body = RepairPointerWalkLoops(loop.Body);
        if (body.Nodes is not [IfStmtNode
            {
                Condition: ConditionNode condition,
                True: BreakStmtNode,
                False: null
            }])
            return loop with { Body = body };

        if (!TryGetSingleStepAddress(condition.Lhs, out var baseSymbol)
            && !TryGetSingleStepAddress(condition.Rhs, out baseSymbol))
            return loop with { Body = body };

        var update = new AssignNode(
            new IdentifierNode(baseSymbol),
            new BinaryOperationNode(
                BinaryOperation.Operator.Add,
                new IdentifierNode(baseSymbol),
                new NumberLiteral(1)));
        return loop with { Body = body with { Nodes = body.Nodes.Add(update) } };
    }

    private static bool TryGetSingleStepAddress(Node node, out Symbol symbol)
    {
        if (node is MemAddressNode
            {
                Value: BinaryOperationNode
                {
                    Op: BinaryOperation.Operator.Add,
                    Lhs: IdentifierNode { Symbol: var baseSymbol },
                    Rhs: NumberLiteral { Number: 1 }
                }
            })
        {
            symbol = baseSymbol;
            return true;
        }

        symbol = null!;
        return false;
    }
}
