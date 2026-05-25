using System;
using System.Collections.Generic;
using System.Linq;
using Gee.External.Capstone.X86;

namespace Revbro.Core.Decompilation.SSA;

public class MemoryAddress
{
    private readonly X86MemoryOperandValue _mem;

    public MemoryAddress(X86MemoryOperandValue mem)
    {
        if ((mem.Base != null && mem.Base.Id == X86RegisterId.Invalid) ||
                (mem.Index != null && mem.Index.Id == X86RegisterId.Invalid) ||
                (mem.Segment != null && mem.Segment.Id == X86RegisterId.Invalid))
        {
            throw new Exception("invalid encoding of memory address");
        }

        _mem = mem;
    }

    public X86Register Base => _mem.Base;
    public long Displacement => _mem.Displacement;
    public X86Register Index => _mem.Index;
    public int Scale => _mem.Scale;
    public X86Register Segment => _mem.Segment;

    public override string ToString()
        => $"{Segment?.Id.ToString() ?? ""}[{Base?.Id.ToString() ?? ""}{(Index != null ? $" + {Index.Id}*{Scale}" : "")}{(Displacement != 0 ? $" + {Displacement}" : "")}]";
}

public record Value(string Name, uint Version, TypeInfo Type)
{
    public sealed override string ToString() => $"{Name}{Version}";
}

public record Destination();

// TODO: when C# 15 will be released use a union
public abstract record Instruction
{
    public sealed override string ToString()
        => this switch
        {
            Copy v => $"{v.Result.Type} {v.Result} = {v.Src}",
            Input v => $"{v.Result.Type} {v.Result} = INPUT({v.Register})",
            Const v => $"{v.Result.Type} {v.Result} = {v.Immediate}",
            Load v => $"{v.Result.Type} {v.Result} = {v.Address}",
            Store v => $"{v.Address} = {v.Data}",
            Call v => $"{v.Result} = CALL {v.Target}({string.Join(", ", v.Arguments.Select(a => a))})",
            Syscall v => $"{v.Result.Type} {v.Result} = SYSCALL {v.Number}({string.Join(", ", v.Arguments.Select(a => a))})",

            BinaryOperation v => $"{v.Result.Type} {v.Result} = {v.LHS} {BinaryOperation.GetOpChars(v.Op)} {v.RHS}",

            _ => throw new NotImplementedException(),
        };
}

public record Copy(Value Result, Value Src) : Instruction;

// For unresolved values, like trying to read a register that does not have a value
public record Input(Value Result, Registers.X86Register Register) : Instruction;

public record Const(Value Result, long Immediate) : Instruction;

public record Load(Value Result, MemoryAddress Address) : Instruction;

public record Store(MemoryAddress Address, Value Data) : Instruction;

public record Call(Value Result, CallTarget Target, IReadOnlyList<Value> Arguments) : Instruction;

public record Syscall(Value Result, Value Number, IReadOnlyList<Value> Arguments) : Instruction;

public record BinaryOperation(BinaryOperation.Operator Op, Value Result, Value LHS, Value RHS) : Instruction
{
    public enum Operator
    {
        Add,
        Sub,
    }

    public static string GetOpChars(Operator op)
        => op switch
        {
            Operator.Add => "+",
            Operator.Sub => "-",
        };
}
