using System;

namespace Disassembler.Core.Decompilation.Model;

public enum SymbolicType { Constant, StackPointer, GlobalPointer, Register, String }

public class SymbolicValue(string defaultRep)
{
    public SymbolicType Type { get; init; } = SymbolicType.Register;
    public ulong NumericValue { get; init; } // constants or offsets
    public string Representation { get; init; } = defaultRep; // names ("var_8", "puts", "eax")

    public SymbolicValue() : this("")
    {
    }

    // Factory for constants
    public static SymbolicValue Constant(ulong value) => new(value.ToString()) 
    { 
        Type = SymbolicType.Constant, 
        NumericValue = value 
    };

    // Factory for stack variables
    public static SymbolicValue StackVar(long offset) => new($"local_{Math.Abs(offset):X}")
    {
        Type = SymbolicType.StackPointer,
        NumericValue = (ulong) Math.Abs(offset)
    };
    
    public static SymbolicValue String(string content) => new($"\"{content}\"")
    {
        Type = SymbolicType.String
    };
    
    public static SymbolicValue Global(string name, ulong address) => new(name)
    {
        Type = SymbolicType.GlobalPointer,
        NumericValue = address
    };

    public override string ToString() => Type switch
    {
        SymbolicType.Constant => NumericValue.ToString(),
        SymbolicType.StackPointer => $"&local_{NumericValue:X}",
        _ => Representation
    };
}