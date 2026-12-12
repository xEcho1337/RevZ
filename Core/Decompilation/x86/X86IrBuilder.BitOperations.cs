using System.Numerics;
using Gee.External.Capstone.X86;
using RevZ.Core.IR;

namespace RevZ.Core.Decompilation.x86;

public partial class X86IrBuilder
{
    private void ParseBitTest(X86Instruction instr)
    {
        var operand = instr.Details.Operands[0];
        var index = instr.Details.Operands[1];

        if (operand.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var address = (ulong)instr.Address;
        var value = GetRegister(operand.Register, instr);
        var bit = index.Type == X86OperandType.Register
            ? GetRegister(index.Register, instr)
            : CreateConstValue(false, index.Size, index.Immediate);
        var mask = CreateConstValue(false, operand.Size, operand.Size * 8 - 1);
        var maskedIndex = CreateNamedValue("bit_index", new IntType(false, operand.Size));
        Add(new BinaryOperation(BinaryOperation.Operator.And, maskedIndex, bit, mask), [bit, mask], address);
        var shifted = CreateNamedValue("bit_shift", new IntType(false, operand.Size));
        Add(new BinaryOperation(BinaryOperation.Operator.RShiftLogical, shifted, value, maskedIndex), [value, maskedIndex], address);
        var carry = CreateNamedValue("carry", new IntType(false, 1));
        var one = CreateConstValue(false, operand.Size, 1);
        Add(new BinaryOperation(BinaryOperation.Operator.And, carry, shifted, one), [shifted, one], address);
        _lastCarry = carry;
        _lastComparison = null;
        _lastOverflow = null;
    }

    private void ParseRotate(X86Instruction instr)
    {
        var destination = instr.Details.Operands[0];
        var countOperand = instr.Details.Operands[1];

        if (destination.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var dest = Registers.GetRegister(destination.Register);
        var value = GetRegister(destination.Register, instr);
        var count = countOperand.Type == X86OperandType.Immediate
            ? CreateConstValue(false, countOperand.Size, countOperand.Immediate)
            : GetRegister(countOperand.Register, instr);

        if (!TryGetConst(value, out var raw) || !TryGetConst(count, out var amount))
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var bits = destination.Size * 8;
        var shift = (int)(amount & (bits - 1));
        var mask = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;
        var rotated = shift == 0
            ? unchecked((ulong)raw) & mask
            : ((unchecked((ulong)raw) >> shift) | (unchecked((ulong)raw) << (bits - shift))) & mask;

        WriteRegister(dest, CreateConstValue(false, destination.Size, unchecked((long)rotated)), (ulong)instr.Address);
        var previousOverflow = _lastOverflow;
        _lastOverflow = shift switch
        {
            0 => previousOverflow,
            1 => CreateConstValue(false, TypeInfo.Bit8,
                (long)(((rotated >> (bits - 1)) ^ (rotated >> (bits - 2))) & 1)),
            _ when UsesRyzenSemantics => previousOverflow,
            _ => null,
        };
        _lastComparison = null;
        _lastCarry = shift == 0 ? _lastCarry : CreateConstValue(false, TypeInfo.Bit8, (long)(rotated >> (bits - 1)));
    }

    private void ParseRotateThroughCarry(X86Instruction instr)
    {
        var destination = instr.Details.Operands[0];
        var countOperand = instr.Details.Operands[1];
        if (destination.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var dest = Registers.GetRegister(destination.Register);
        var value = GetRegister(destination.Register, instr);
        var count = countOperand.Type == X86OperandType.Immediate
            ? CreateConstValue(false, countOperand.Size, countOperand.Immediate)
            : GetRegister(countOperand.Register, instr);
        if (!TryGetConst(value, out var raw) || !TryGetConst(count, out var amount))
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var bits = destination.Size * 8;
        var shift = (int)(amount & 0x1f);
        var effective = shift % (bits + 1);
        if (effective == 0)
        {
            _lastComparison = null;
            return;
        }

        var carry = _lastCarry is Const c && c.Immediate != 0 ? 1UL : 0UL;
        var extended = (carry << bits) | (unchecked((ulong)raw) & ((1UL << bits) - 1));
        extended = ((extended << effective) | (extended >> (bits + 1 - effective))) & ((1UL << (bits + 1)) - 1);
        WriteRegister(dest, CreateConstValue(false, destination.Size, unchecked((long)(extended & ((1UL << bits) - 1)))), (ulong)instr.Address);

        _lastCarry = CreateConstValue(false, TypeInfo.Bit8, (long)(extended >> bits));
        var previousOverflow = _lastOverflow;
        _lastOverflow = effective switch
        {
            1 => CreateConstValue(false, TypeInfo.Bit8,
                (long)(((extended >> (bits - 1)) ^ (extended >> (bits - 2))) & 1)),
            _ when UsesRyzenSemantics => previousOverflow,
            _ => null,
        };

        _lastComparison = null;
    }

    private void ParseBitScan(X86Instruction instr, bool leading)
    {
        var destination = instr.Details.Operands[0];
        var source = instr.Details.Operands[1];

        if (destination.Type != X86OperandType.Register || source.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var dest = Registers.GetRegister(destination.Register);
        var old = GetRegister(destination.Register, instr);
        var input = GetRegister(source.Register, instr);
        var result = old;

        if (TryGetConst(input, out var raw))
        {
            var bits = source.Size * 8;
            var value = unchecked((ulong)raw);
            if (value != 0)
            {
                var index = leading
                    ? BitOperations.LeadingZeroCount(value) - (64 - bits)
                    : BitOperations.TrailingZeroCount(value);
                result = CreateConstValue(false, destination.Size, index);
            }
            else
            {
                result = UsesRyzenSemantics ? old : UnknownRegister(dest);
            }
        }

        WriteRegister(dest, result, (ulong)instr.Address);
        _lastComparison = new LastComparison(input, CreateConstValue(false, source.Size, 0), (ulong)instr.Address);
        _lastOverflow = null;
    }

    private void ParseLzcnt(X86Instruction instr)
    {
        var destination = instr.Details.Operands[0];
        var source = instr.Details.Operands[1];

        if (destination.Type != X86OperandType.Register || source.Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var input = GetRegister(source.Register, instr);

        if (!TryGetConst(input, out var raw))
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var bits = source.Size * 8;
        var value = unchecked((ulong)raw);
        var count = value == 0 ? bits : BitOperations.LeadingZeroCount(value) - (64 - bits);

        WriteRegister(Registers.GetRegister(destination.Register),
            CreateConstValue(false, destination.Size, count), (ulong)instr.Address);

        _lastComparison = null;
        _lastOverflow = null;
        _lastCarry = CreateConstValue(false, TypeInfo.Bit8, value == 0 ? 1 : 0);
    }

    private void ParseShiftDouble(X86Instruction instr)
    {
        var operands = instr.Details.Operands;
        if (operands.Length != 3
            || operands[0].Type != X86OperandType.Register
            || operands[1].Type != X86OperandType.Register)
        {
            InvalidateUnsupportedInstruction(instr);
            return;
        }

        var destination = Registers.GetRegister(operands[0].Register);
        var lhs = GetRegister(operands[0].Register, instr);
        var rhs = GetRegister(operands[1].Register, instr);
        var count = operands[2].Type switch
        {
            X86OperandType.Immediate => CreateConstValue(false, operands[2].Size, operands[2].Immediate),
            X86OperandType.Register => GetRegister(operands[2].Register, instr),
            _ => throw new InvalidEncodingException(instr)
        };

        if (TryGetConst(lhs, out var left)
            && TryGetConst(rhs, out var right)
            && TryGetConst(count, out var amount))
        {
            var bits = destination.Size * 8;
            var shift = (int)(amount & (bits - 1));
            var result = shift == 0
                ? left
                : (long)((unchecked((ulong)left) << shift)
                         | (unchecked((ulong)right) >> (bits - shift)));
            WriteRegister(destination, CreateConstValue(false, destination.Size, result), (ulong)instr.Address);
        }
        else
        {
            WriteRegister(destination, UnknownRegister(destination), (ulong)instr.Address);
        }

        _lastComparison = null;
        _lastOverflow = null;
    }
}
