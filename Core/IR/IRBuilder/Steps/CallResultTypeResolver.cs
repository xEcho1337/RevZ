using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder.Steps;

public static class CallResultTypeResolver
{
    public static void Run(IEnumerable<Function> functions)
    {
        foreach (var function in functions)
        {
            foreach (var call in function.Blocks
                         .SelectMany(block => block.Instructions)
                         .Select(pair => pair.Item1)
                         .OfType<Call>()
                         .ToArray())
            {
                if (call.Result is not NamedValue oldResult
                    || call.FunctionTarget is not { HasSignature: true } target
                    || target.ReturnType is UnknownType
                    || oldResult.Type == target.ReturnType)
                    continue;

                var newResult = new NamedValue(oldResult.Name, oldResult.Version, target.ReturnType);
                foreach (var user in oldResult.UsedBy.ToArray())
                    user.UpdateOperand(oldResult, newResult);

                var valueIndex = function.Values.IndexOf(oldResult);
                if (valueIndex >= 0)
                    function.Values[valueIndex] = newResult;

                call.Result = newResult;
            }
        }
    }
}
