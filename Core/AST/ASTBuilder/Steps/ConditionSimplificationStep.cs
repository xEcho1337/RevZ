using System;
using System.Collections.Immutable;
using System.Linq;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

public sealed class ConditionSimplificationStep : IAstStep
{
    public void Run(AstFunctionContext context)
    {
        // The outer block is always a BlockNode, so we can safely cast
        context.Body = (BlockNode) SimplifyNode(context.Body);
    }

    public static Node SimplifyCondition(Node condition)
    {
        if (condition is not LogicalNotNode { Value: ConditionNode comparison })
            return condition;

        return comparison with { Op = Negate(comparison.Op) };
    }

    private static Node SimplifyNode(Node node)
        => node switch
        {
            BlockNode block => block with
            {
                Nodes = block.Nodes.Select(SimplifyNode).ToImmutableArray()
            },
            IfStmtNode statement => statement with
            {
                Condition = SimplifyCondition(statement.Condition),
                True = SimplifyNode(statement.True),
                False = statement.False is null ? null : SimplifyNode(statement.False)
            },
            WhileStmtNode statement => statement with
            {
                Condition = statement.Condition is null
                    ? null
                    : SimplifyCondition(statement.Condition),
                Body = (BlockNode) SimplifyNode(statement.Body)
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
