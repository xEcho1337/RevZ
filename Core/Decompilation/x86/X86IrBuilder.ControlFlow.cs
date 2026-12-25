using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Gee.External.Capstone.X86;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder;

namespace RevZ.Core.Decompilation.x86;

public partial class X86IrBuilder
{
    public static readonly FrozenDictionary<X86InstructionId, (Comparison.Operand, bool)> JccInfo =
        new Dictionary<X86InstructionId, (Comparison.Operand, bool)>
        {
            [X86InstructionId.X86_INS_JE] = (Comparison.Operand.Equal, false),

            [X86InstructionId.X86_INS_JG] = (Comparison.Operand.Greater, true),
            [X86InstructionId.X86_INS_JGE] = (Comparison.Operand.GreaterEqual, true),

            [X86InstructionId.X86_INS_JL] = (Comparison.Operand.Less, true),
            [X86InstructionId.X86_INS_JLE] = (Comparison.Operand.LessEqual, true),

            [X86InstructionId.X86_INS_JNE] = (Comparison.Operand.NotEqual, false),

            // TODO: JNO, JNP, JNS

            // TODO: JO, JP

            [X86InstructionId.X86_INS_JS] = (Comparison.Operand.Less, true),

            [X86InstructionId.X86_INS_JA] = (Comparison.Operand.Greater, false),
            [X86InstructionId.X86_INS_JAE] = (Comparison.Operand.GreaterEqual, false),

            [X86InstructionId.X86_INS_JB] = (Comparison.Operand.Less, false),
            [X86InstructionId.X86_INS_JBE] = (Comparison.Operand.LessEqual, false),

            // TODO: JC
        }.ToFrozenDictionary();

    private static bool IsUndefinedArgument(Value value, Register register)
        => value is InitialRegisterValue v && v.Register == register;

    private (FrozenDictionary<Register, Value>, FrozenSet<Register>) CaptureCallRegisters(ulong address)
    {
        var values = new Dictionary<Register, Value>();
        var defined = new HashSet<Register>();

        foreach (var register in CallConvs.SelectMany(callConv => callConv.Arguments).Distinct())
        {
            var hasValue = Regs.ContainsKey(register)
                || Predecessors.Any(pred => pred.Registers.ContainsKey(register));

            if (!hasValue)
                continue;

            var value = GetRegister(register, address);
            values[register] = value;

            if (!IsUndefinedArgument(value, register))
                defined.Add(register);
        }

        return (values.ToFrozenDictionary(), defined.ToFrozenSet());
    }

    private void ClobberCallerSaved()
    {
        // Call results are not modeled yet: treat output registers as clobbered.
        var outputs = CallConvs.Select(callConv => callConv.Output).ToHashSet();

        foreach (var register in CallConvs.SelectMany(callConv => callConv.CallerSaved).Distinct())
        {
            if (!outputs.Contains(register))
                Regs.Remove(register);
        }
    }

    private (OperatorTarget, Value) GetOperatorTarget(X86Instruction instr, X86Operand op)
    {
        OperatorTarget target;
        Value valueUsed;
        switch (op.Type)
        {
            case X86OperandType.Register:
                valueUsed = GetRegister(op.Register, instr);
                target = new TargetRegister(valueUsed);
                break;
            case X86OperandType.Immediate:
                valueUsed = CreateConstValue(true, op.Size, op.Immediate);
                target = new TargetAbsolute((Const)valueUsed);
                break;
            case X86OperandType.Memory:
                valueUsed = ComputeMemAddr(op.Memory, instr);
                target = new TargetMemAddress(valueUsed);
                break;

            default:
                throw new InvalidEncodingException(instr);
        }

        return (target, valueUsed);
    }

    private bool IsNoReturnTarget(OperatorTarget target)
        => target is TargetAbsolute { Value: Const value }
           && NoReturnTargets.Contains(unchecked((ulong)value.Immediate));

    private static Dictionary<ulong, ulong> CodeAddresses(X86Instruction[] instructions)
    {
        var addresses = new Dictionary<ulong, ulong>();
        ulong? next = null;

        for (var index = instructions.Length - 1; index >= 0; index--)
        {
            var instruction = instructions[index];

            if (instruction.Id != X86InstructionId.X86_INS_NOP)
                next = (ulong)instruction.Address;

            if (next is { } address)
                addresses[(ulong)instruction.Address] = address;
        }

        return addresses;
    }

    // Function entry, instructions after control flow, and direct jump targets.

    private HashSet<ulong> CollectLeaders(X86Instruction[] asm)
    {
        HashSet<ulong> leaders = [];
        if (asm.Length == 0)
            return leaders;

        var codeAddresses = CodeAddresses(asm);

        if (codeAddresses.TryGetValue((ulong)asm[0].Address, out var entry))
            leaders.Add(entry);

        for (var i = 0; i < asm.Length; i++)
        {
            var instr = asm[i];
            var isJump = instr.Id == X86InstructionId.X86_INS_JMP || JccInfo.ContainsKey(instr.Id);
            var noReturn = instr.Id == X86InstructionId.X86_INS_CALL
                && instr.Details.Operands[0] is { Type: X86OperandType.Immediate } call
                && NoReturnTargets.Contains(unchecked((ulong)call.Immediate));
            if (!isJump && instr.Id != X86InstructionId.X86_INS_RET && !noReturn)
                continue;

            if (isJump
                && instr.Details.Operands.Length > 0
                && instr.Details.Operands[0].Type == X86OperandType.Immediate)
            {
                var target = unchecked((ulong)instr.Details.Operands[0].Immediate);
                if (codeAddresses.TryGetValue(target, out var destination))
                    leaders.Add(destination);
            }

            if (i + 1 < asm.Length && codeAddresses.TryGetValue((ulong)asm[i + 1].Address, out var next))
                leaders.Add(next);
        }

        return leaders;
    }

    private Dictionary<ulong, ulong[]> CollectPredecessors(X86Instruction[] asm, HashSet<ulong> leaders)
    {
        var incoming = leaders.ToDictionary(address => address, _ => new HashSet<ulong>());
        var codeAddresses = CodeAddresses(asm);
        var source = codeAddresses.GetValueOrDefault((ulong)asm[0].Address, (ulong)asm[0].Address);
        for (var index = 0; index < asm.Length; index++)
        {
            var instruction = asm[index];
            var address = (ulong)instruction.Address;

            if (instruction.Id == X86InstructionId.X86_INS_NOP)
                continue;

            if (leaders.Contains(address))
                source = address;
            var conditional = JccInfo.ContainsKey(instruction.Id);
            var jump = conditional || instruction.Id == X86InstructionId.X86_INS_JMP;
            if (jump && instruction.Details.Operands[0] is { Type: X86OperandType.Immediate } operand
                && codeAddresses.TryGetValue(unchecked((ulong)operand.Immediate), out var destination)
                && incoming.TryGetValue(destination, out var targets))
                targets.Add(source);

            var noReturn = instruction.Id == X86InstructionId.X86_INS_CALL
                && instruction.Details.Operands[0] is { Type: X86OperandType.Immediate } call
                && NoReturnTargets.Contains(unchecked((ulong)call.Immediate));
            if (instruction.Id != X86InstructionId.X86_INS_JMP
                && instruction.Id != X86InstructionId.X86_INS_RET && !noReturn
                && index + 1 < asm.Length
                && codeAddresses.TryGetValue((ulong)asm[index + 1].Address, out var next)
                && incoming.TryGetValue(next, out var fallThrough))
                fallThrough.Add(source);
        }
        return incoming.ToDictionary(pair => pair.Key, pair => pair.Value.Order().ToArray());
    }

    public void ParseJcc(X86Instruction instr, (Comparison.Operand, bool) info)
    {
        var addr = (ulong)instr.Address;

        var op = info.Item1;
        var signed = info.Item2;

        var dest = instr.Details.Operands[0];
        if (dest.Type != X86OperandType.Immediate)
            throw new InvalidEncodingException(instr);

        if (_lastComparison == null)
        {
            if (_lastCarry is { } carry
                && instr.Id is X86InstructionId.X86_INS_JB or X86InstructionId.X86_INS_JAE)
            {
                var zero = CreateConstValue(false, carry.Type.Size, 0);
                var carryCondition = CreateNamedValue("carry_condition", new BooleanType());
                var predicate = instr.Id == X86InstructionId.X86_INS_JB
                    ? Comparison.Operand.NotEqual : Comparison.Operand.Equal;
                Add(new Comparison(carryCondition, carry, zero, predicate, false), [carry, zero], addr);
                var carryJump = CreateConstValue(true, dest.Size, dest.Immediate);
                AddBlock(new CBranch(carryCondition, new TargetAbsolute(carryJump), null, null), [carryCondition, carryJump], addr);
                return;
            }

            // Unmodeled flag producers still leave a conditional edge. Preserve both
            // paths instead of inventing an unconditional branch.
            var fallbackJump = CreateConstValue(true, dest.Size, dest.Immediate);
            var condition = CreateNamedValue("flag", new BooleanType());
            AddBlock(new CBranch(condition, new TargetAbsolute(fallbackJump), null, null), [condition, fallbackJump], addr);
            return;
        }

        var cmpVal = CreateNamedValue("cmp", new BooleanType());
        Add(
            new Comparison(cmpVal, _lastComparison.Lhs, _lastComparison.Rhs, op, signed),
            [_lastComparison.Lhs, _lastComparison.Rhs],
            _lastComparison.Address
        );

        var jumpTo = CreateConstValue(true, dest.Size, dest.Immediate);
        AddBlock(new CBranch(cmpVal, new TargetAbsolute(jumpTo), null, null), [cmpVal, jumpTo], addr);
    }
}
