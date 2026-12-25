using System.Collections.Generic;
using Gee.External.Capstone.X86;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder;

namespace RevZ.Core.Decompilation.x86;

public partial class X86IrBuilder
{
    private readonly List<RegisterWrite> _stackRegisterWrites = [];
    private Register StackRegister => Registers.RSP with { Size = PointerSize };
    private Register FrameRegister => Registers.RBP with { Size = PointerSize };

    protected override void WriteRegister(Register register, Value value, ulong address)
    {
        base.WriteRegister(register, value, address);

        if (register.Name is "rsp" or "rbp")
            _stackRegisterWrites.Add(new RegisterWrite(register, Regs[register], address, CurrentBlockEntryAddress ?? address));
    }

    private Value AdjustStack(long displacement, ulong address)
    {
        var previous = GetRegister(StackRegister, address);
        var result = CreateNamedValue("stack", AddressType);
        var amount = CreateConstValue(true, PointerSize, displacement);
        Add(new BinaryOperation(BinaryOperation.Operator.Add, result, previous, amount), [previous, amount], address);
        WriteRegister(StackRegister, result, address);
        return result;
    }

    private void PushValue(Value value, byte width, ulong address)
    {
        var destination = AdjustStack(-width, address);
        Add(new Store(destination, value), [destination, value], address);
    }

    private void ParsePush(X86Instruction instruction)
    {
        var operand = instruction.Details.Operands[0];
        var address = (ulong)instruction.Address;
        var width = operand.Size == 2 ? (byte)2 : PointerSize;
        var value = operand.Type switch
        {
            X86OperandType.Register => GetRegister(operand.Register, instruction),
            X86OperandType.Immediate => CreateConstValue(true, width, operand.Immediate),
            X86OperandType.Memory => LoadOperand(operand, instruction),
            _ => UnknownRegister(StackRegister)
        };
        PushValue(value, width, address);
    }

    private Value PopValue(byte width, ulong address)
    {
        var source = GetRegister(StackRegister, address);
        var result = CreateNamedValue("popped", new UnknownType(width));
        Add(new Load(result, source), source, address);
        AdjustStack(width, address);
        return result;
    }

    private void PopRegister(Register register, byte width, ulong address)
        => WriteRegister(register, PopValue(width, address), address);

    private void ParsePop(X86Instruction instruction)
    {
        var operand = instruction.Details.Operands[0];
        var address = (ulong)instruction.Address;
        var width = operand.Size == 2 ? (byte)2 : PointerSize;
        var value = PopValue(width, address);

        if (operand.Type == X86OperandType.Register)
            WriteRegister(Registers.GetRegister(operand.Register), value, address);
        else if (operand.Type == X86OperandType.Memory)
        {
            // POP computes a memory destination using the incremented stack pointer.
            var destination = ComputeMemAddr(operand.Memory, instruction);
            Add(new Store(destination, value), [destination, value], address);
        }
    }

    private void ParseEnter(X86Instruction instruction)
    {
        var address = (ulong)instruction.Address;
        var operands = instruction.Details.Operands;

        if (operands.Length != 2 || (operands[1].Immediate & 31) != 0)
        {
            WriteRegister(StackRegister, UnknownRegister(StackRegister), address);
            WriteRegister(FrameRegister, UnknownRegister(FrameRegister), address);
            return;
        }

        PushValue(GetRegister(FrameRegister, address), PointerSize, address);
        WriteRegister(FrameRegister, GetRegister(StackRegister, address), address);
        AdjustStack(-unchecked((ushort)operands[0].Immediate), address);
    }
}
