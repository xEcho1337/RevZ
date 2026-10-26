using System;
using System.Collections.Generic;
using Revbro.Core.AST;

namespace Revbro.Core.IR.IRBuilder.Steps;

public static class CommonSubexpressionElimination
{
    public static void Run(Function func)
    {
        foreach (BasicBlock block in func.Blocks)
        {
            var expressions = new Dictionary<string, Value>();
            foreach (var (inst, _) in block.Instructions)
            {
                if (inst is not BinaryOperation op)
                    continue;

                var key = op.Lhs + BinaryOperation.GetOpChars(op.Op) + op.Rhs;
                
                if (expressions.TryGetValue(key, out var existing))
                {
                    // If an expression already exist then use that
                    foreach (var user in op.Result.UsedBy.ToArray())
                        user.UpdateOperand(op.Result, existing);

                    // DeadCodeElimination will remove the unused variable.
                    continue;
                }

                expressions[key] = op.Result;
            }
        }
    }
}