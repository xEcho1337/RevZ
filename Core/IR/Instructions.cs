using System;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Linq;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

// TODO: when C# 15 will be released use a union
public abstract class Instruction(Value[] operands)
{
    public Value[] Operands { get; private set; } = operands;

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

    public bool HasSideEffects { get; }

    public sealed override string ToString()
        => this switch
        {
            Phi v => $"{v.Result.Type} {v.Result} = PHI({string.Join(", ", v.Inputs)})",
            Copy v => $"{v.Result.Type} {v.Result} = {v.Src}",
            Load v => $"{v.Result.Type} {v.Result} = LOAD({v.Address})",
            Store v => $"{v.Address} = STORE({v.Data})",
            ZeroExtend v => $"{v.Result.Type} {v.Result} = ZEXTEND({v.Int} TO u{v.ToSize * 8})",
            SignExtend v => $"{v.Result.Type} {v.Result} = SEXTEND({v.Int} TO i{v.ToSize * 8})",
            Comparison v => $"{v.Result.Type} {v.Result} = CMP({v.LHS} {Comparison.GetOpChars(v.Op)}{(v.Signed ? " (signed)" : "")} {v.RHS})",
            Call v => $"{(v.Result != null ? $"{v.Result.Type} {v.Result} = " : "")}CALL {(v.FunctionTarget != null ? v.FunctionTarget.Name : v.Target)}{(v.Arguments.Length > 0 ? $"({string.Join(", ", v.Arguments)})" : "")}",
            Syscall v => $"{v.Result.Type} {v.Result} = SYSCALL {v.Operands[0]}({string.Join(", ", v.Operands.Skip(1).Select(a => a))})",

            BinaryOperation v => $"{v.Result.Type} {v.Result} = {v.LHS} {BinaryOperation.GetOpChars(v.Op)} {v.RHS}",

            Unreachable => "UNREACHABLE",
            Branch v => $"GOTO {(v.BlockTarget != null ? v.BlockTarget.GetLabel() : v.Target)}",
            CBranch v => $"IF ({v.Cmp}) GOTO {(v.TrueTarget != null ? v.TrueTarget.GetLabel() : v.Target.ToString())}{(v.FalseTarget != null ? $" ELSE {v.FalseTarget.GetLabel()}" : "")}",
            Return => "RET",

            _ => throw new NotImplementedException(),
        };
}

public abstract class InstructionValue(NamedValue result, Value[] operands) : Instruction(operands)
{
    public NamedValue Result { get; init; } = result;
}

public class Phi : InstructionValue
{
    public BasicBlock?[] Blocks { get; }
    public Value[] Inputs => Operands;

    public Phi(NamedValue result, BasicBlock?[] blocks, Value[] inputs)
        : base(result, inputs)
    {
        Debug.Assert(blocks.Length == inputs.Length, "`blocks` and `inputs` must be of the same length");

        foreach (var input in Inputs)
            input.UsedBy.Add(this);

        Blocks = blocks;
    }

    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        var idx = UpdateOperandGetIndex(oldValue, newValue);
        if (newValue is Const)
            Blocks[idx] = null;
    }
}

public class Copy(NamedValue result, Value src) : InstructionValue(result, [src])
{
    public Value Src => Operands[0];
}

public class Load(NamedValue result, Value address) : InstructionValue(result, [address])
{
    public Value Address => Operands[0];

    public new bool HasSideEffects { get; } = true;
}

public class Store(Value address, Value data) : Instruction([address, data])
{
    public Value Address => Operands[0];
    public Value Data => Operands[1];

    public new bool HasSideEffects { get; } = true;
}

// Zero-extends an integer
public class ZeroExtend(NamedValue result, Value @int, byte toSize) : InstructionValue(result, [@int])
{
    public byte ToSize { get; init; } = toSize;
    public Value Int => Operands[0];
}

// Sign-extends an integer
public class SignExtend(NamedValue result, Value @int, byte toSize) : InstructionValue(result, [@int])
{
    public byte ToSize { get; init; } = toSize;
    public Value Int => Operands[0];
}

public class Comparison(NamedValue result, Value lhs, Value rhs, Comparison.Operand op, bool signed) : InstructionValue(result, [lhs, rhs])
{
    public Operand Op { get; init; } = op;
    public bool Signed { get; init; } = signed;
    public Value LHS => Operands[0];
    public Value RHS => Operands[1];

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

// Not an `InstructionValue` because Result can be null and is not necessary for copy propagation.
// The first operand is the Value of OperatorTarget, followed by the call arguments.
public class Call(
    Value? result,
    OperatorTarget target,
    FrozenDictionary<Register, Value> regs,
    FrozenSet<Register>? definedRegisters = null) : Instruction([target.Value])
{
    // TODO
    public Value? Result { get; init; } = result;
    public OperatorTarget Target { get; set; } = target;

    /// <summary>Register values captured at the call site, used to resolve arguments later.</summary>
    public FrozenDictionary<Register, Value> Regs { get; init; } = regs;

    /// <summary>Argument registers that hold a value defined by the caller.</summary>
    public FrozenSet<Register> DefinedRegisters { get; init; } = definedRegisters ?? [];

    public Function? FunctionTarget { get; set; }

    /// <summary>Arguments are stored after the target in <see cref="Instruction.Operands"/>.</summary>
    public Value[] Arguments => Operands[1..];

    public new bool HasSideEffects { get; } = true;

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
        // If equal to `target.Value`
        if (idx == 0) {
            if (newValue is Const c)
                Target = new TargetAbsolute(c);
            Target.Value = newValue;
        }
    }
}

// The first operand is the syscall number
public class Syscall(NamedValue result, Value[] arguments) : InstructionValue(result, arguments)
{
    public Value[] Arguments => Operands;

    public new bool HasSideEffects { get; } = true;
}

public class BinaryOperation(BinaryOperation.Operator op, NamedValue result, Value lhs, Value rhs) : Instruction([lhs, rhs])
{
    public Operator Op { get; init; } = op;
    public NamedValue Result { get; init; } = result;
    public Value LHS => Operands[0];
    public Value RHS => Operands[1];

    public enum Operator
    {
        Add,
        Sub,

        LShift,
        RShift,

        And,
        Or,
        Xor,
    }

    public static string GetOpChars(Operator op)
        => op switch
        {
            Operator.Add => "+",
            Operator.Sub => "-",

            Operator.LShift => "<<",
            Operator.RShift => ">>",

            Operator.And => "&",
            Operator.Or => "|",
            Operator.Xor => "^",
        };
}

public abstract class Terminator(Value[] operands) : Instruction(operands);

public class Unreachable() : Terminator([]);

public class Branch(OperatorTarget target, BasicBlock? blockTarget) : Terminator([target.Value])
{
    public OperatorTarget Target { get; set; } = target;
    public BasicBlock? BlockTarget { get; set; } = blockTarget;

    public new bool HasSideEffects { get; } = true;

    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        var idx = UpdateOperandGetIndex(oldValue, newValue);
        // If equal to `target.Value`
        if (idx == 0) {
            if (newValue is Const c)
                Target = new TargetAbsolute(c);
            Target.Value = newValue;
        }
    }
}

// `TrueTarget` and `FalseTarget` are assigned to a non-null value on CFG construction
// The first operand is the Value of OperatorTarget
public class CBranch(Value cmp, OperatorTarget target, BasicBlock? trueTarget, BasicBlock? falseTarget) : Terminator([cmp, target.Value])
{
    public OperatorTarget Target { get; set; } = target;
    public BasicBlock? TrueTarget { get; set; } = trueTarget;
    public BasicBlock? FalseTarget { get; set; } = falseTarget;
    public Value Cmp => Operands[0];

    public new bool HasSideEffects { get; } = true;

    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        var idx = UpdateOperandGetIndex(oldValue, newValue);
        // If equal to `target.Value`
        if (idx == 0) {
            if (newValue is Const c)
                Target = new TargetAbsolute(c);
            Target.Value = newValue;
        }
    }
}

// TODO:
public class Return() : Terminator([])
{
    public new bool HasSideEffects { get; } = true;
}
