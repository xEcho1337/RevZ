using System;
using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder.Steps;

public static class AlgebraicSimplification
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            for (var i = block.Instructions.Count - 1; i >= 0; i--)
            {
                if (block.Instructions[i].Item1 is not BinaryOperation operation)
                    continue;

                var replacement = TrySimplify(operation);
                if (replacement == null)
                    continue;

                foreach (var used in operation.Result.UsedBy.ToArray())
                    used.UpdateOperand(operation.Result, replacement);

                foreach (var operand in operation.Operands)
                    operand.UsedBy.Remove(operation);

                function.Values.Remove(operation.Result);
                block.Instructions.RemoveAt(i);
            }
        }
    }

    private static Value? TrySimplify(BinaryOperation operation)
    {
        var lhs = operation.Lhs;
        var rhs = operation.Rhs;

        if (ReferenceEquals(lhs, rhs))
        {
            return operation.Op switch
            {
                BinaryOperation.Operator.And or BinaryOperation.Operator.Or
                    => CanReplaceWith(lhs, operation.Result) ? lhs : null,
                BinaryOperation.Operator.Sub or BinaryOperation.Operator.Xor
                    => CreateZero(operation.Result),
                BinaryOperation.Operator.Div when IsKnownNonZero(lhs)
                    => CreateOne(operation.Result),
                _ => null,
            };
        }

        var lhsZero = IsZero(lhs);
        var rhsZero = IsZero(rhs);
        var lhsOne = IsOne(lhs);
        var rhsOne = IsOne(rhs);

        if (lhsZero || rhsZero)
        {
            var identity = operation.Op switch
            {
                BinaryOperation.Operator.Add when lhsZero && CanReplaceWith(rhs, operation.Result)
                    => rhs,
                BinaryOperation.Operator.Add when rhsZero && CanReplaceWith(lhs, operation.Result)
                    => lhs,
                BinaryOperation.Operator.Sub when rhsZero && CanReplaceWith(lhs, operation.Result)
                    => lhs,
                BinaryOperation.Operator.Or or BinaryOperation.Operator.Xor when lhsZero
                    && CanReplaceWith(rhs, operation.Result)
                    => rhs,
                BinaryOperation.Operator.Or or BinaryOperation.Operator.Xor when rhsZero
                    && CanReplaceWith(lhs, operation.Result)
                    => lhs,
                _ => null
            };
            
            if (identity != null)
                return identity;

            var zero = CreateZero(operation.Result);
            
            if (zero == null)
                return null;

            return operation.Op switch
            {
                BinaryOperation.Operator.And or BinaryOperation.Operator.Mul
                    => zero,
                BinaryOperation.Operator.LShift
                    or BinaryOperation.Operator.RShift
                    or BinaryOperation.Operator.RShiftLogical when lhsZero
                    => zero,
                BinaryOperation.Operator.Div when lhsZero && IsKnownNonZero(rhs)
                    => zero,
                _ => null,
            };
        }

        if (lhsOne || rhsOne)
        {
            switch (operation.Op)
            {
                case BinaryOperation.Operator.Mul:
                {
                    var value = lhsOne ? rhs : lhs;
                    if (CanReplaceWith(value, operation.Result))
                        return value;
                    break;
                }
                case BinaryOperation.Operator.Div
                    when rhsOne
                         && CanReplaceWith(lhs, operation.Result):
                    return lhs;
            }
        }

        switch (operation.Op)
        {
            case BinaryOperation.Operator.Sub:
                SimplifyZeroComparisons(operation);
                return null;
            case BinaryOperation.Operator.LShift
                or BinaryOperation.Operator.RShift
                or BinaryOperation.Operator.RShiftLogical
                when rhsZero
                     && CanReplaceWith(lhs, operation.Result):
            case BinaryOperation.Operator.And when IsFullWidthMask(lhs, rhs) && CanReplaceWith(lhs, operation.Result):
                return lhs;
            case BinaryOperation.Operator.And when IsFullWidthMask(rhs, lhs) && CanReplaceWith(rhs, operation.Result):
                return rhs;
            case BinaryOperation.Operator.Or when IsFullWidthMask(lhs, rhs)
                && CanReplaceWith(lhs, operation.Result) || IsFullWidthMask(rhs, lhs)
                && CanReplaceWith(rhs, operation.Result):
                return CreateAllOnes(operation.Result);
            default:
                return null;
        }
    }

    private static void SimplifyZeroComparisons(BinaryOperation subtraction)
    {
        var result = subtraction.Result;

        if (result.Type.Size is not (1 or 2 or 4 or 8)
            || !IsNumeric(result.Type)
            || !IsNumeric(subtraction.Lhs.Type)
            || !IsNumeric(subtraction.Rhs.Type)
            || subtraction.Lhs.Type.Size != result.Type.Size
            || subtraction.Rhs.Type.Size != result.Type.Size)
            return;

        foreach (var comparison in result.UsedBy.OfType<Comparison>().Distinct().ToArray())
        {
            var zero = ReferenceEquals(comparison.Lhs, result) ? comparison.Rhs : comparison.Lhs;

            if (comparison.Op is not (Comparison.Operand.Equal or Comparison.Operand.NotEqual)
                || !IsZero(zero)
                || zero.Type.Size != result.Type.Size)
                continue;

            comparison.UpdateOperand(zero, subtraction.Rhs);
            comparison.UpdateOperand(result, subtraction.Lhs);
        }
    }

    private static bool CanReplaceWith(Value value, Value result)
        => value.Type == result.Type
            || value.Type is IntType && IsNumeric(result.Type) && value.Type.Size <= result.Type.Size
                && IsOnlyZeroTested(result, new HashSet<Value>(ReferenceEqualityComparer.Instance));

    private static bool IsOnlyZeroTested(Value value, HashSet<Value> path)
    {
        if (value.UsedBy.Count == 0 || !path.Add(value))
            return false;

        foreach (var user in value.UsedBy)
        {
            // Equality with zero observes neither signedness nor extension bits.
            if (user is Comparison { Op: Comparison.Operand.Equal or Comparison.Operand.NotEqual } comparison
                && (ReferenceEquals(comparison.Lhs, value) && IsZero(comparison.Rhs)
                    || ReferenceEquals(comparison.Rhs, value) && IsZero(comparison.Lhs)))
                continue;

            // TEST commonly reaches the comparison through x & x.
            if (user is BinaryOperation { Op: BinaryOperation.Operator.And or BinaryOperation.Operator.Or } operation
                && ReferenceEquals(operation.Lhs, value) && ReferenceEquals(operation.Rhs, value)
                && operation.Result.Type.Size >= value.Type.Size && IsOnlyZeroTested(operation.Result, path))
                continue;

            return false;
        }

        path.Remove(value);
        return true;
    }

    private static bool IsZero(Value value)
        => value is Const constant && ReadUnsigned(constant) == 0;

    private static bool IsOne(Value value)
        => value is Const constant && ReadUnsigned(constant) == 1;

    private static bool IsKnownNonZero(Value value)
        => value is Const constant && ReadUnsigned(constant) != 0;

    private static ulong ReadUnsigned(Const constant)
    {
        var bits = constant.Size * 8;
        var value = unchecked((ulong)constant.Immediate);
        return bits >= 64 ? value : value & ((1UL << bits) - 1);
    }

    private static bool IsNumeric(TypeInfo type)
        => type is IntType or BooleanType or UnknownType;

    private static Const? CreateZero(Value result)
        => IsNumeric(result.Type)
            ? new Const(false, result.Type.Size, 0)
            : null;

    private static Const? CreateOne(Value result)
        => IsNumeric(result.Type)
            ? new Const(false, result.Type.Size, 1)
            : null;

    private static Const? CreateAllOnes(Value result)
        => IsNumeric(result.Type)
            ? new Const(false, result.Type.Size, -1)
            : null;

    private static bool IsFullWidthMask(Value value, Value mask)
    {
        if (!IsNumeric(value.Type)
            || mask is not Const constant)
            return false;

        var bits = value.Type.Size * 8;
        if (bits == 0)
            return false;

        var expected = bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
        var actual = unchecked((ulong)constant.Immediate);
        return (actual & expected) == expected
               && constant.Size >= value.Type.Size;
    }
}
