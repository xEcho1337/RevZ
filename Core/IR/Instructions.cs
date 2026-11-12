using System;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Linq;
using RevZ.Core.IR.IRBuilder;

namespace RevZ.Core.IR;

// TODO: when C# 15 will be released use a union
public abstract class Instruction(Value[] operands, bool hasSideEffects = false)
{
    public Value[] Operands { get; private set; } = operands;
    public bool HasSideEffects { get; } = hasSideEffects;

    protected void ReplaceOperands(Value[] operands) => Operands = operands;

    protected int UpdateOperandGetIndex(Value oldValue, Value newValue)
    {
        int index = Array.IndexOf(Operands, oldValue);
        if (index == -1)
            throw new Exception("Given operand not found");

        oldValue.UsedBy.Remove(this);
        Operands[index] = newValue;
        newValue.UsedBy.Add(this);
        return index;
    }

    public virtual void UpdateOperand(Value oldValue, Value newValue)
    {
        _ = UpdateOperandGetIndex(oldValue, newValue);
    }
    
    public sealed override string ToString()
        => this switch
        {
            Phi v => $"{v.Result.Type} {v.Result} = PHI({string.Join(", ", v.Inputs)})",
            Copy v => $"{v.Result.Type} {v.Result} = {v.Src}",
            Load v => $"{v.Result.Type} {v.Result} = LOAD({v.Address})",
            Store v => $"{v.Address} = STORE({v.Data})",
            ZeroExtend v => $"{v.Result.Type} {v.Result} = ZEXTEND({v.Int} TO u{v.ToSize * 8})",
            SignExtend v => $"{v.Result.Type} {v.Result} = SEXTEND({v.Int} TO i{v.ToSize * 8})",
            Comparison v => $"{v.Result.Type} {v.Result} = CMP({v.Lhs} {Comparison.GetOpChars(v.Op)}{(v.Signed ? " (signed)" : "")} {v.Rhs})",
            Call v => $"{(v.Result != null ? $"{v.Result.Type} {v.Result} = " : "")}CALL {(v.FunctionTarget != null ? v.FunctionTarget.Name : v.Target)}{(v.Arguments.Length > 0 ? $"({string.Join(", ", v.Arguments)})" : "")}",
            Syscall v => $"{v.Result.Type} {v.Result} = SYSCALL {v.Operands[0]}({string.Join(", ", v.Operands.Skip(1).Select(a => a))})",

            BinaryOperation v => $"{v.Result.Type} {v.Result} = {v.Lhs} {BinaryOperation.GetOpChars(v.Op)} {v.Rhs}",

            Unreachable => "UNREACHABLE",
            Branch v => $"GOTO {(v.BlockTarget != null ? v.BlockTarget.GetLabel() : v.Target)}",
            CBranch v => $"IF ({v.Cmp}) GOTO {(v.TrueTarget != null ? v.TrueTarget.GetLabel() : v.Target.ToString())}{(v.FalseTarget != null ? $" ELSE {v.FalseTarget.GetLabel()}" : "")}",
            Return => "RET",

            _ => throw new NotImplementedException(),
        };
}

public abstract class InstructionValue(NamedValue result, Value[] operands, bool hasSideEffects = false) 
    : Instruction(operands, hasSideEffects)
{
    public NamedValue Result { get; } = result;
}

public class Phi : InstructionValue
{
    public BasicBlock[] Blocks { get; }
    public Value[] Inputs => Operands;

    public Phi(NamedValue result, BasicBlock[] blocks, Value[] inputs)
        : base(result, inputs)
    {
        Debug.Assert(blocks.Length == inputs.Length, "`blocks` and `inputs` must be of the same length");

        foreach (var input in Inputs)
            input.UsedBy.Add(this);

        Blocks = blocks;
    }
}

public class Copy(NamedValue result, Value src) : InstructionValue(result, [src])
{
    public Value Src => Operands[0];
}

// Loads are pure for the purposes of decompilation. A volatile-memory model can
// be added later if a target needs reads with observable side effects.
public class Load(NamedValue result, Value address) : InstructionValue(result, [address])
{
    public Value Address => Operands[0];
}

public class Store(Value address, Value data) : Instruction([address, data], true)
{
    public Value Address => Operands[0];
    public Value Data => Operands[1];
}

public class ZeroExtend(NamedValue result, Value @int, byte toSize) : InstructionValue(result, [@int])
{
    public byte ToSize { get; } = toSize;
    public Value Int => Operands[0];
}

public class SignExtend(NamedValue result, Value @int, byte toSize) : InstructionValue(result, [@int])
{
    public byte ToSize { get; } = toSize;
    public Value Int => Operands[0];
}

public class Comparison(NamedValue result, Value lhs, Value rhs, Comparison.Operand op, bool signed) : InstructionValue(result, [lhs, rhs])
{
    public Operand Op { get; } = op;
    public bool Signed { get; } = signed;
    public Value Lhs => Operands[0];
    public Value Rhs => Operands[1];

    public enum Operand
    {
        Equal,
        NotEqual,

        Greater,
        GreaterEqual,
        Less,
        LessEqual,
    }

    public static string GetOpChars(Operand op)
        => op switch
        {
            Operand.Equal => "==",
            Operand.NotEqual => "!=",

            Operand.Greater => ">",
            Operand.GreaterEqual => ">=",
            Operand.Less => "<",
            Operand.LessEqual => "<=",
        };
}

// Not an InstructionValue: Result is nullable and unused by copy propagation.
// Operand 0 is the target; arguments follow.
public class Call(
    Value? result,
    OperatorTarget target,
    FrozenDictionary<Register, Value> regs,
    FrozenSet<Register>? definedRegisters = null) : Instruction([target.Value], true)
{
    public Value? Result { get; } = result;
    public OperatorTarget Target { get; set; } = target;
    public FrozenDictionary<Register, Value> Regs { get; } = regs;
    public FrozenSet<Register> DefinedRegisters { get; } = definedRegisters ?? [];
    public Function? FunctionTarget { get; set; }

    // Arguments follow the target in Operands.
    public Value[] Arguments => Operands[1..];

    public void SetArguments(Value[] arguments)
    {
        foreach (var argument in Arguments)
            argument.UsedBy.Remove(this);

        var operands = new Value[arguments.Length + 1];
        operands[0] = Operands[0];
        arguments.CopyTo(operands, 1);
        ReplaceOperands(operands);

        foreach (var argument in arguments)
            argument.UsedBy.Add(this);
    }

    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        var idx = UpdateOperandGetIndex(oldValue, newValue);
        // Operand 0 is the target.
        if (idx != 0) return;
        if (newValue is Const c)
            Target = new TargetAbsolute(c);
        Target.Value = newValue;
    }
}

// Operand 0 is the syscall number.
public class Syscall(NamedValue result, Value[] arguments) : InstructionValue(result, arguments, true);

public class BinaryOperation(BinaryOperation.Operator op, NamedValue result, Value lhs, Value rhs) 
    : InstructionValue(result, [lhs, rhs])
{
    public new NamedValue Result { get; } = result;
    public Operator Op { get; } = op;
    public Value Lhs => Operands[0];
    public Value Rhs => Operands[1];

    public enum Operator
    {
        Add,
        Sub,
        Mul,
        Div,

        LShift,
        RShift,
        RShiftLogical,

        And,
        Or,
        Xor
    }

    public static string GetOpChars(Operator op)
        => op switch
        {
            Operator.Add => "+",
            Operator.Sub => "-",
            Operator.Mul => "*",
            Operator.Div => "/",

            Operator.LShift => "<<",
            Operator.RShift => ">>",
            Operator.RShiftLogical => ">>",

            Operator.And => "&",
            Operator.Or => "|",
            Operator.Xor => "^",
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, null)
        };
}

public abstract class Terminator(Value[] operands, bool hasSideEffects = false) : Instruction(operands, hasSideEffects);

public class Unreachable() : Terminator([]);

public class Branch(OperatorTarget target, BasicBlock? blockTarget) : Terminator([target.Value], true)
{
    public OperatorTarget Target { get; set; } = target;
    public BasicBlock? BlockTarget { get; set; } = blockTarget;

    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        var idx = UpdateOperandGetIndex(oldValue, newValue);
        // Operand 0 is the target.
        if (idx != 0) return;
        if (newValue is Const c)
            Target = new TargetAbsolute(c);
        Target.Value = newValue;
    }
}

// Targets are filled by CFG construction; operand 0 is the comparison.
public class CBranch(Value cmp, OperatorTarget target, BasicBlock? trueTarget, BasicBlock? falseTarget) : Terminator([cmp, target.Value], true)
{
    public OperatorTarget Target { get; set; } = target;
    public BasicBlock? TrueTarget { get; set; } = trueTarget;
    public BasicBlock? FalseTarget { get; set; } = falseTarget;
    public Value Cmp => Operands[0];
    
    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        var idx = UpdateOperandGetIndex(oldValue, newValue);
        // Operand 0 is the comparison; operand 1 is the branch target.
        if (idx != 1) return;
        if (newValue is Const c)
            Target = new TargetAbsolute(c);
        Target.Value = newValue;
    }
}

public class Return() : Terminator([], true);
