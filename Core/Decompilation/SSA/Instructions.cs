using System;
using System.Collections.Generic;
using System.Linq;
using Revbro.Core.Decompilation.Model;

namespace Revbro.Core.Decompilation.SSA;

public record Value(string Name, uint Version, TypeInfo Type)
{
    public string Name { get; init; } = Name;
    public uint Version { get; init; } = Version;
    public TypeInfo Type { get; set; } = Type;

    public void ChangeType(TypeInfo new_type)
    {
        Type = new_type;
    }

    public sealed override string ToString() => $"{Name}{Version}";
}

// TODO: when C# 15 will be released use a union
public abstract record Instruction
{
    public sealed override string ToString()
        => this switch
        {
            Copy v => $"{v.Result.Type} {v.Result} = {v.Src}",
            Input v => $"{v.Result.Type} {v.Result} = INPUT({v.Register})",
            Const v => $"{v.Result.Type} {v.Result} = {v.Immediate}",
            Load v => $"{v.Result.Type} {v.Result} = LOAD({v.Address})",
            Store v => $"{v.Address} = STORE({v.Data})",
            ZeroExtend v => $"{v.Result.Type} {v.Result} = ZEXTEND({v.Int} TO u{v.ToSize * 8})",
            SignExtend v => $"{v.Result.Type} {v.Result} = SEXTEND({v.Int} TO i{v.ToSize * 8})",
            Comparison v => $"{v.Result.Type} {v.Result} = CMP({v.LHS} {Comparison.GetOpChars(v.Op)}{(v.Signed ? " (signed)" : "")} {v.RHS})",
            Call v => $"{(v.Result != null ? $"{v.Result.Type} {v.Result} = " : "")}CALL {v.Target}",
            Syscall v => $"{v.Result.Type} {v.Result} = SYSCALL {v.Number}({string.Join(", ", v.Arguments.Select(a => a))})",

            BinaryOperation v => $"{v.Result.Type} {v.Result} = {v.LHS} {BinaryOperation.GetOpChars(v.Op)} {v.RHS}",

            Unreachable => "UNREACHABLE",
            Branch v => $"GOTO {v.Target}",
            CBranch v => $"IF ({v.Cmp}) GOTO {(v.TrueTarget != null ? v.TrueTarget.ToString() : v.Target.ToString())}{(v.FalseTarget != null ? $" ELSE {v.FalseTarget}" : "")}",
            Return => "RET",

            _ => throw new NotImplementedException(),
        };
}

public abstract record Terminator : Instruction;

public record Copy(Value Result, Value Src) : Instruction;

// For unresolved values, like trying to read a register that does not have a value
public record Input(Value Result, Registers.X86Register Register) : Instruction;

public record Const(Value Result, long Immediate) : Instruction;

public record Load(Value Result, Value Address) : Instruction;

public record Store(Value Address, Value Data) : Instruction;

// Zero-extends an integer
public record ZeroExtend(Value Result, Value Int, byte ToSize) : Instruction;

// Sign-extends an integer
public record SignExtend(Value Result, Value Int, byte ToSize) : Instruction;

public record Comparison(Value Result, Value LHS, Value RHS, Comparison.Operand Op, bool Signed) : Instruction
{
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

public record Call(Value? Result, OperatorTarget Target, SSABuilder.FreezedBlockState State) : Instruction;

public record Syscall(Value Result, Value Number, IReadOnlyList<Value> Arguments) : Instruction;

public record BinaryOperation(BinaryOperation.Operator Op, Value Result, Value LHS, Value RHS) : Instruction
{
    public enum Operator
    {
        Add,
        Sub,

        LShift,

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

            Operator.And => "&",
            Operator.Or => "|",
            Operator.Xor => "^",
        };
}
public record Unreachable() : Terminator;

public record Branch(OperatorTarget Target) : Terminator;

// `TrueTarget` and `FalseTarget` are assigned to a non-null value on CFG construction
public record CBranch(Value Cmp, OperatorTarget Target, BasicBlock? TrueTarget, BasicBlock? FalseTarget) : Terminator;

// TODO:
public record Return() : Terminator;
