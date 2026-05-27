using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Revbro.Core.Decompilation.Model;

namespace Revbro.Core.Decompilation.SSA;

public record Value(string Name, uint Version, TypeInfo Type)
{
    public sealed override string ToString() => $"{Name}{Version}";
}

// TODO: when C# 15 will be released use a union
public abstract record Instruction
{
    public sealed override string ToString()
        => this switch
        {
            Unreachable => "UNREACHABLE",
            Copy v => $"{v.Result.Type} {v.Result} = {v.Src}",
            Input v => $"{v.Result.Type} {v.Result} = INPUT({v.Register})",
            Const v => $"{v.Result.Type} {v.Result} = {v.Immediate}",
            Load v => $"{v.Result.Type} {v.Result} = {v.Address}",
            Store v => $"{v.Address} = {v.Data}",
            Branch v => $"GOTO {v.Target}",
            //CBranch v => $"IF ({v.Cmp.LHS} {CBranch.GetOpChars(v.Cmp.Op)} {v.Cmp.RHS}) GOTO rel {v.Relative}",
            Call v => $"{v.Result?.Type.ToString() + " " ?? ""}{v.Result?.ToString() + " = " ?? ""}CALL {v.Target}",
            Return => "RET",
            Syscall v => $"{v.Result.Type} {v.Result} = SYSCALL {v.Number}({string.Join(", ", v.Arguments.Select(a => a))})",

            BinaryOperation v => $"{v.Result.Type} {v.Result} = {v.LHS} {BinaryOperation.GetOpChars(v.Op)} {v.RHS}",

            _ => throw new NotImplementedException(),
        };
}

public record Unreachable() : Instruction;

public record Copy(Value Result, Value Src) : Instruction;

// For unresolved values, like trying to read a register that does not have a value
public record Input(Value Result, Registers.X86Register Register) : Instruction;

public record Const(Value Result, long Immediate) : Instruction;

public record Load(Value Result, Value Address) : Instruction;

public record Store(Value Address, Value Data) : Instruction;

public record Branch(OperatorTarget Target) : Instruction;

public record CBranch(CBranch.Comparison Cmp, BasicBlock TrueTarget, BasicBlock FalseTarget) : Instruction
{
    public enum Operator
    {
        Equal,
    }

    public record Comparison(Operator Op, Value LHS, Value RHS);

    public static string GetOpChars(Operator op)
        => op switch
        {
            Operator.Equal => "==",
        };
}

public record Call(Value? Result, OperatorTarget Target, FrozenDictionary<Registers.X86Register, Value> RegState) : Instruction;

// TODO:
public record Return() : Instruction;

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
