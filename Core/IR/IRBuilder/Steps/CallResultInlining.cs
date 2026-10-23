namespace Revbro.Core.IR.IRBuilder.Steps;

public static class CallResultInlining
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            for (var i = 0; i < block.Instructions.Count; i++)
            {
                if (block.Instructions[i].Item1 is not Call call
                    || call.Result is not { } result
                    || result.UsedBy.Count != 1)
                    continue;

                var user = result.UsedBy[0];
                if (user is not Store)
                    continue;

                user.UpdateOperand(result, new InlineCallValue(call, result.Type));
                foreach (var operand in call.Operands)
                    operand.UsedBy.Remove(call);
                function.Values.Remove(result);
                block.Instructions.RemoveAt(i--);
            }
        }
    }
}
