using System;

namespace Revbrrr.Core.Decompilation.Model;

public enum SymbolicType { Constant, StackPointer, StackValue, GlobalPointer, Register, String }

public class SymbolicValue(string defaultRep)
{
    public SymbolicType Type { get; init; } = SymbolicType.Register;
    public ulong NumericValue { get; init; } // constants or offsets
    public string Representation { get; init; } = defaultRep; // names ("var_8", "puts", "eax")

    public SymbolicValue() : this("")
    {
    }

    public static SymbolicValue Constant(ulong value) => new(value.ToString()) 
    { 
        Type = SymbolicType.Constant, 
        NumericValue = value 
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
    
    public static SymbolicValue Stack(string name, ulong address) => new(name)
    {
        Type = SymbolicType.StackPointer,
        NumericValue = address
    };

    public override string ToString() => Type switch
    {
        SymbolicType.Constant => NumericValue.ToString(),
        _ => Representation
    };
}
