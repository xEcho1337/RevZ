using System;

namespace Disassembler.Core.Decompilation.Model;

public enum ValueType { Constant, StackPointer, GlobalPointer, Expression, Register, StringLiteral }

public class SymbolicValue(string defaultRep)
{
    public ValueType Type { get; init; } = ValueType.Register;
    public ulong NumericValue { get; init; } // constants or offsets
    public string Representation { get; init; } = defaultRep; // names ("var_8", "puts", "eax")

    public SymbolicValue() : this("")
    {
    }

    // Factory for constants
    public static SymbolicValue Constant(ulong value) => new(value.ToString()) 
    { 
        Type = ValueType.Constant, 
        NumericValue = value 
    };

    // Factory for stack variables
    public static SymbolicValue StackVar(long offset) => new($"local_{Math.Abs(offset):X}")
    {
        Type = ValueType.StackPointer,
        NumericValue = (ulong) Math.Abs(offset)
    };
    
    public static SymbolicValue String(string content) => new($"\"{content}\"")
    {
        Type = ValueType.StringLiteral
    };
    
    public static SymbolicValue Global(string name, ulong address) => new(name)
    {
        Type = ValueType.GlobalPointer,
        NumericValue = address
    };

    public override string ToString() => Type switch
    {
        ValueType.Constant => NumericValue.ToString(),
        ValueType.StackPointer => $"&local_{NumericValue:X}",
        _ => Representation
    };
}