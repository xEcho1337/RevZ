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

                ReplaceResult(function, call, oldResult, target.ReturnType);
            }
        }
    }

    public static void InferResultWidths(IEnumerable<Function> functions)
    {
        foreach (var function in functions)
        {
            foreach (var call in function.Blocks.SelectMany(block => block.Instructions)
                         .Select(pair => pair.Item1).OfType<Call>())
            {
                if (call.Result is not NamedValue { Type: UnknownType } result
                    || call.FunctionTarget is { HasSignature: true })
                    continue;

                var width = GetConsumedWidth(result);
                if (width > 0 && width < result.Type.Size)
                    ReplaceResult(function, call, result, new IntType(null, width));
            }
        }
    }

    private static byte GetConsumedWidth(NamedValue result)
    {
        byte width = 0;
        foreach (var user in result.UsedBy)
        {
            // Low-register reads are represented as a mask with a narrow result.
            // Every use must discard the high bits before the call result can shrink.
            if (user is not BinaryOperation { Op: BinaryOperation.Operator.And } mask
                || mask.Result.Type.Size is not (TypeInfo.Bit8 or TypeInfo.Bit16 or TypeInfo.Bit32))
                return 0;

            var other = ReferenceEquals(mask.Lhs, result) ? mask.Rhs : mask.Lhs;
            if (other is not Const constant
                || constant.Immediate != (1L << (mask.Result.Type.Size * 8)) - 1)
                return 0;

            if (mask.Result.Type.Size > width)
                width = mask.Result.Type.Size;
        }

        return width;
    }

    private static void ReplaceResult(Function function, Call call, NamedValue oldResult, TypeInfo type)
    {
        var newResult = new NamedValue(oldResult.Name, oldResult.Version, type);
        foreach (var user in oldResult.UsedBy.ToArray())
            user.UpdateOperand(oldResult, newResult);

        var valueIndex = function.Values.FindIndex(value => ReferenceEquals(value, oldResult));
        if (valueIndex >= 0)
            function.Values[valueIndex] = newResult;

        // Captured registers are also used when call arguments are resolved later.
        foreach (var consumer in function.Blocks.SelectMany(block => block.Instructions)
                     .Select(pair => pair.Item1).OfType<Call>())
            consumer.ReplaceCapturedRegister(oldResult, newResult);

        call.Result = newResult;
    }
}
