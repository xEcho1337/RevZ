using System;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Linq;
using RevZ.Core.IR.IRBuilder;

namespace RevZ.Core.IR;

// TODO: when C# 15 will be released use a union
public abstract record Instruction(Value[] Operands, bool HasSideEffects = false)
{
    public Value[] Operands { get; private set; } = Operands;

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
    
    // TODO: Move this into it's own code builder
    public sealed override string ToString()
        => this switch
        {
            Phi v => $"{v.Result.Type} {v.Result} = PHI({string.Join(", ", v.Inputs)})",
            Copy v => $"{v.Result.Type} {v.Result} = {v.Src}",
            Load v => $"{v.Result.Type} {v.Result} = LOAD({v.Address})",
            Store v => $"STORE({v.Address}, {v.Data})",
            ZeroExtend v => $"{v.Result.Type} {v.Result} = ZEXTEND({v.Int} TO u{v.ToSize * 8})",
            SignExtend v => $"{v.Result.Type} {v.Result} = SEXTEND({v.Int} TO i{v.ToSize * 8})",
            Comparison v => $"{v.Result.Type} {v.Result} = CMP({v.Lhs} {Comparison.GetOpChars(v.Op)}{(v.Signed ? " (signed)" : "")} {v.Rhs})",
            Select v => $"{v.Result.Type} {v.Result} = SELECT({v.Condition}, {v.TrueValue}, {v.FalseValue})",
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

public abstract record InstructionValue(NamedValue Result, Value[] Operands, bool HasSideEffects = false) 
    : Instruction(Operands, HasSideEffects)
{
    public NamedValue Result { get; } = Result;
}

public record Phi : InstructionValue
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

public record Copy(NamedValue Result, Value Src) : InstructionValue(Result, [Src])
{
    public Value Src => Operands[0];
}

public record Select(NamedValue Result, Value Condition, Value TrueValue, Value FalseValue)
    : InstructionValue(Result, [Condition, TrueValue, FalseValue])
{
    public Value Condition => Operands[0];
    public Value TrueValue => Operands[1];
    public Value FalseValue => Operands[2];
}

public record Load(NamedValue Result, Value Address) : InstructionValue(Result, [Address])
{
    public Value Address => Operands[0];
}

public record Store(Value Address, Value Data) : Instruction([Address, Data], true)
{
    public Value Address => Operands[0];
    public Value Data => Operands[1];
}

public record ZeroExtend(NamedValue Result, Value Int, byte ToSize) : InstructionValue(Result, [Int])
{
    public byte ToSize { get; } = ToSize;
    public Value Int => Operands[0];
}

public record SignExtend(NamedValue Result, Value Int, byte ToSize) : InstructionValue(Result, [Int])
{
    public byte ToSize { get; } = ToSize;
    public Value Int => Operands[0];
}

public record Comparison(NamedValue Result, Value Lhs, Value Rhs, Comparison.Operand Op, bool Signed)
    : InstructionValue(Result, [Lhs, Rhs])
{
    public Operand Op { get; } = Op;
    public bool Signed { get; } = Signed;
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
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, null)
        };
}

public record Call(
    Value? Result,
    OperatorTarget Target,
    FrozenDictionary<Register, Value> Regs,
    FrozenSet<Register>? DefinedRegisters = null) : Instruction([Target.Value], true)
{
    public Value? Result { get; set; } = Result;
    public OperatorTarget Target { get; set; } = Target;
    public FrozenDictionary<Register, Value> Regs { get; private set; } = Regs;
    public FrozenSet<Register> DefinedRegisters { get; private set; } = DefinedRegisters ?? [];

    internal void ReplaceCapturedRegister(Value oldValue, Value newValue)
    {
        if (!Regs.Values.Any(value => ReferenceEquals(value, oldValue)))
            return;
        Regs = Regs.ToFrozenDictionary(pair => pair.Key,
            pair => ReferenceEquals(pair.Value, oldValue) ? newValue : pair.Value);
        DefinedRegisters = DefinedRegisters.Where(register =>
            Regs[register] is not InitialRegisterValue initial || initial.Register != register).ToFrozenSet();
    }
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
public record Syscall(NamedValue Result, Value[] Arguments) : InstructionValue(Result, Arguments, true);

public record BinaryOperation(BinaryOperation.Operator Op, NamedValue Result, Value Lhs, Value Rhs) 
    : InstructionValue(Result, [Lhs, Rhs])
{
    public new NamedValue Result { get; } = Result;
    public Operator Op { get; } = Op;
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

public abstract record Terminator(Value[] Operands, bool HasSideEffects = false) : Instruction(Operands, HasSideEffects);

public record Unreachable() : Terminator([]);

public record Branch(OperatorTarget Target, BasicBlock? BlockTarget) : Terminator([Target.Value], true)
{
    public OperatorTarget Target { get; set; } = Target;
    public BasicBlock? BlockTarget { get; set; } = BlockTarget;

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
public record CBranch(Value Cmp, OperatorTarget Target, BasicBlock? TrueTarget, BasicBlock? FalseTarget)
    : Terminator([Cmp, Target.Value], true)
{
    public OperatorTarget Target { get; set; } = Target;
    public BasicBlock? TrueTarget { get; set; } = TrueTarget;
    public BasicBlock? FalseTarget { get; set; } = FalseTarget;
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

public record Return : Terminator
{
    public Return(Value? value)
        : base(value is null ? [] : [value], true)
    {
        value?.UsedBy.Add(this);
    }

    public Value? Value => Operands.Length == 0 ? null : Operands[0];
}
