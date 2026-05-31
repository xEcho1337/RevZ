using System;

namespace Revbro.Core.IR;

// TODO: when C# 15 will be released use a union
public abstract record TypeInfo(byte Size)
{
    public const byte Bit8 = 1;
    public const byte Bit16 = 2;
    public const byte Bit32 = 4;
    public const byte Bit64 = 8;

    public sealed override string ToString()
        => this switch
        {
            UnknownType v => $"_unknown{v.Size}",
            VoidType => "void",
            IntType v => $"{(v.Signed != null ? (v.Signed.Value ? "i" : "u") : "i/u")}{v.Size * 8}",
            BooleanType => "bool",
            PointerType v => $"*{v.Inner}",

            _ => throw new NotImplementedException(),
        };
}

public record UnknownType(byte Size) : TypeInfo(Size);
public record VoidType() : TypeInfo(0);
public record IntType(bool? Signed, byte Size) : TypeInfo(Size);
public record BooleanType() : TypeInfo(Bit8);
public record PointerType(TypeInfo Inner, byte Size) : TypeInfo(Size);
