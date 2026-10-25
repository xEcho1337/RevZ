using System;
using System.Collections.Immutable;
using System.Linq;
using Revbro.Core.IR;

namespace Revbro.Core.AST;

public static class ConditionSimplification
{
    public static Block Run(Block block)
        => (Block)SimplifyNode(block);

    public static Node SimplifyCondition(Node condition)
    {
        if (condition is not LogicalNot { Value: Condition comparison })
            return condition;

        return comparison with { Op = Negate(comparison.Op) };
    }

    private static Node SimplifyNode(Node node)
        => node switch
        {
            Block block => block with
            {
                Nodes = block.Nodes.Select(SimplifyNode).ToImmutableArray()
            },
            IfStmt statement => statement with
            {
                Condition = SimplifyCondition(statement.Condition),
                True = SimplifyNode(statement.True),
                False = statement.False is null ? null : SimplifyNode(statement.False)
            },
            WhileStmt statement => statement with
            {
                Condition = statement.Condition is null
                    ? null
                    : SimplifyCondition(statement.Condition),
                Body = Run(statement.Body)
            },
            _ => node
        };

    private static Comparison.Operand Negate(Comparison.Operand operand)
        => operand switch
        {
            Comparison.Operand.Equal => Comparison.Operand.NotEqual,
            Comparison.Operand.NotEqual => Comparison.Operand.Equal,
            Comparison.Operand.Less => Comparison.Operand.GreaterEqual,
            Comparison.Operand.Greater => Comparison.Operand.LessEqual,
            Comparison.Operand.LessEqual => Comparison.Operand.Greater,
            Comparison.Operand.GreaterEqual => Comparison.Operand.Less,
            _ => throw new ArgumentOutOfRangeException(nameof(operand), operand, null)
        };
}
