using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.IR;

// TODO: when C# 15 will be released use a union
public abstract record Instruction
{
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
            Syscall v => $"{v.Result.Type} {v.Result} = SYSCALL {v.Number}({string.Join(", ", v.Arguments.Select(a => a))})",

            BinaryOperation v => $"{v.Result.Type} {v.Result} = {v.LHS} {BinaryOperation.GetOpChars(v.Op)} {v.RHS}",

            Unreachable => "UNREACHABLE",
            Branch v => $"GOTO {(v.BlockTarget != null ? v.BlockTarget.GetLabel() : v.Target)}",
            CBranch v => $"IF ({v.Cmp}) GOTO {(v.TrueTarget != null ? v.TrueTarget.GetLabel() : v.Target.ToString())}{(v.FalseTarget != null ? $" ELSE {v.FalseTarget.GetLabel()}" : "")}",
            Return => "RET",

            _ => throw new NotImplementedException(),
        };
}

public record Phi(Value Result, FrozenSet<(BasicBlock, Value)> Inputs) : Instruction;

public record Copy(Value Result, Value Src) : Instruction;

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

public record Call(Value? Result, OperatorTarget Target, Function? FunctionTarget, FrozenDictionary<Register, Value> Regs, ImmutableArray<Value>? Arguments) : Instruction
{
    public Function? FunctionTarget { get; set; } = FunctionTarget;
}

public record Syscall(Value Result, Value Number, IReadOnlyList<Value> Arguments) : Instruction;

public record BinaryOperation(BinaryOperation.Operator Op, Value Result, Value LHS, Value RHS) : Instruction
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

public abstract record Terminator : Instruction;

public record Unreachable() : Terminator;

public record Branch(OperatorTarget Target, BasicBlock? BlockTarget) : Terminator
{
    public BasicBlock? BlockTarget { get; set; } = BlockTarget;
}

// `TrueTarget` and `FalseTarget` are assigned to a non-null value on CFG construction
public record CBranch(Value Cmp, OperatorTarget Target, BasicBlock? TrueTarget, BasicBlock? FalseTarget) : Terminator
{
    public BasicBlock? TrueTarget { get; set; } = TrueTarget;
    public BasicBlock? FalseTarget { get; set; } = FalseTarget;
}

// TODO:
public record Return() : Terminator;
