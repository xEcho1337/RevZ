using System;
using System.Collections.Frozen;
using System.Linq;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

// TODO: when C# 15 will be released use a union
public abstract record Instruction(Value[] Operands)
{
    public virtual void UpdateOperand(Value oldValue, Value newValue)
    {
        int index = Array.IndexOf(Operands, oldValue);
        if (index == -1)
            throw new Exception("Given operand not found");

        Operands[index] = newValue;
    }

    public bool HasSideEffects { get; }

    public sealed override string ToString()
        => this switch
        {
            Phi v => $"{v.Result.Type} {v.Result} = PHI({string.Join(", ", v.Inputs.Select(i => i.Item2))})",
            Copy v => $"{v.Result.Type} {v.Result} = {v.Src}",
            Load v => $"{v.Result.Type} {v.Result} = LOAD({v.Address})",
            Store v => $"{v.Address} = STORE({v.Data})",
            ZeroExtend v => $"{v.Result.Type} {v.Result} = ZEXTEND({v.Int} TO u{v.ToSize * 8})",
            SignExtend v => $"{v.Result.Type} {v.Result} = SEXTEND({v.Int} TO i{v.ToSize * 8})",
            Comparison v => $"{v.Result.Type} {v.Result} = CMP({v.LHS} {Comparison.GetOpChars(v.Op)}{(v.Signed ? " (signed)" : "")} {v.RHS})",
            Call v => $"{(v.Result != null ? $"{v.Result.Type} {v.Result} = " : "")}CALL {(v.FunctionTarget != null ? v.FunctionTarget.Name : v.Target)}{(v.Arguments != null ? $"({string.Join(", ", v.Arguments)})" : "")}",
            Syscall v => $"{v.Result.Type} {v.Result} = SYSCALL {v.Operands[0]}({string.Join(", ", v.Operands.Skip(1).Select(a => a))})",

            BinaryOperation v => $"{v.Result.Type} {v.Result} = {v.LHS} {BinaryOperation.GetOpChars(v.Op)} {v.RHS}",

            Unreachable => "UNREACHABLE",
            Branch v => $"GOTO {(v.BlockTarget != null ? v.BlockTarget.GetLabel() : v.Target)}",
            CBranch v => $"IF ({v.Cmp}) GOTO {(v.TrueTarget != null ? v.TrueTarget.GetLabel() : v.Target.ToString())}{(v.FalseTarget != null ? $" ELSE {v.FalseTarget.GetLabel()}" : "")}",
            Return => "RET",

            _ => throw new NotImplementedException(),
        };
}

public abstract record InstructionValue(NamedValue Result, Value[] Operands) : Instruction(Operands);

public record Phi(NamedValue Result, (BasicBlock?, Value)[] Inputs) : InstructionValue(Result, Inputs.Select(i => i.Item2).ToArray())
{
    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        int index = Array.IndexOf(Operands, oldValue);
        if (index == -1)
            throw new Exception("Given operand not found");

        Operands[index] = newValue;
        Inputs[index] = (newValue is Const ? null : Inputs[index].Item1, newValue);
    }
}

public record Copy(NamedValue Result, Value Src) : InstructionValue(Result, [Src]);

public record Load(NamedValue Result, Value Address) : InstructionValue(Result, [Address])
{
    public new bool HasSideEffects { get; } = true;
}

public record Store(Value Address, Value Data) : Instruction([Address, Data])
{
    public new bool HasSideEffects { get; } = true;
}

// Zero-extends an integer
public record ZeroExtend(NamedValue Result, Value Int, byte ToSize) : InstructionValue(Result, [Int]);

// Sign-extends an integer
public record SignExtend(NamedValue Result, Value Int, byte ToSize) : InstructionValue(Result, [Int]);

public record Comparison(NamedValue Result, Value LHS, Value RHS, Comparison.Operand Op, bool Signed) : InstructionValue(Result, [LHS, RHS])
{
    public Value LHS { get; private set; } = LHS;
    public Value RHS { get; private set; } = RHS;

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

    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        base.UpdateOperand(oldValue, newValue);

        if (ReferenceEquals(LHS, oldValue))
            LHS = newValue;
        else
            RHS = newValue;
    }
}

// Not an `InstructionValue` because Result can be null and is not necessary for copy propagation.
// The first operand is the Value of OperatorTarget
public record Call(Value? Result, OperatorTarget Target, Function? FunctionTarget, FrozenDictionary<Register, Value> Regs, Value[]? Arguments) : Instruction(Arguments?.Append(Target.Value).ToArray() ?? [Target.Value])
{
    public Function? FunctionTarget { get; set; } = FunctionTarget;

    public new bool HasSideEffects { get; } = true;

    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        if (ReferenceEquals(Target.Value, oldValue))
        {
            Operands[^1] = newValue;
            Target.Value = newValue;
            return;
        }

        int index = Array.IndexOf(Operands, oldValue);
        if (index == -1)
            throw new Exception("Given operand not found");

        Operands[index] = newValue;
        Arguments?[index] = newValue;
    }
}

// The first operand is the syscall number
public record Syscall(NamedValue Result, Value[] Operands) : InstructionValue(Result, Operands)
{
    public new bool HasSideEffects { get; } = true;
}

public record BinaryOperation(BinaryOperation.Operator Op, NamedValue Result, Value LHS, Value RHS) : Instruction([LHS, RHS])
{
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

public abstract record Terminator(Value[] Operands) : Instruction(Operands);

public record Unreachable() : Terminator([]);

public record Branch(OperatorTarget Target, BasicBlock? BlockTarget) : Terminator([Target.Value])
{
    public BasicBlock? BlockTarget { get; set; } = BlockTarget;

    public new bool HasSideEffects { get; } = true;

    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        if (!ReferenceEquals(Target.Value, oldValue))
            throw new Exception("Given operand not found");

        Operands[0] = newValue;
        Target.Value = newValue;
    }
}

// `TrueTarget` and `FalseTarget` are assigned to a non-null value on CFG construction
// The first operand is the Value of OperatorTarget
public record CBranch(Value Cmp, OperatorTarget Target, BasicBlock? TrueTarget, BasicBlock? FalseTarget) : Terminator([Cmp, Target.Value])
{
    public Value Cmp { get; private set; } = Cmp;
    public BasicBlock? TrueTarget { get; set; } = TrueTarget;
    public BasicBlock? FalseTarget { get; set; } = FalseTarget;

    public new bool HasSideEffects { get; } = true;

    public override void UpdateOperand(Value oldValue, Value newValue)
    {
        base.UpdateOperand(oldValue, newValue);

        if (ReferenceEquals(Cmp, oldValue))
            Cmp = newValue;
        else
            Target.Value = newValue;
    }
}

// TODO:
public record Return() : Terminator([])
{
    public new bool HasSideEffects { get; } = true;
}
