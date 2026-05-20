using Revbrrr.Core.Decompilation.Function;

namespace Revbrrr.Core.Decompilation.Model;

public sealed class StackSlot
{
    public StackSlot(long offset, int sizeInBits)
    {
        Offset = offset;
        SizeInBits = sizeInBits;
        Name = $"local_{System.Math.Abs(offset):X}";
    }

    public long Offset { get; }
    public string Name { get; }
    public int SizeInBits { get; private set; }
    public DataType? DataType { get; private set; }
    public bool IsAddressTaken { get; private set; }
    public SymbolicValue? CurrentValue { get; private set; }

    public SymbolicValue AddressSymbol()
    {
        IsAddressTaken = true;
        return new SymbolicValue($"&{Name}")
        {
            Type = SymbolicType.StackPointer,
            NumericValue = (ulong)System.Math.Abs(Offset),
            Representation = $"&{Name}"
        };
    }

    // The symbol representing the variable (always the slot name)
    public SymbolicValue ValueSymbol()
    {
        return new SymbolicValue(Name)
        {
            Type = SymbolicType.StackValue,
            NumericValue = (ulong)System.Math.Abs(Offset),
            Representation = Name
        };
    }

    // The current stored value if any, otherwise the variable symbol.
    public SymbolicValue StoredValueSymbol()
    {
        return CurrentValue ?? ValueSymbol();
    }

    public void Write(SymbolicValue value, int sizeInBits)
    {
        CurrentValue = value;
        if (sizeInBits > 0)
        {
            SizeInBits = sizeInBits;
        }
    }

    public void SetType(DataType dataType)
    {
        DataType = dataType;
    }
}
