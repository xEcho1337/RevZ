using System;
using System.Collections.Generic;
using Revbro.Core.Decompilation.Model;

namespace Revbro.Core.Decompilation.Function;

public enum Primitives { Void, Long, Integer, Short, Char, Double, Float, Boolean }

public record DataType(Primitives primitive, bool pointer)
{
    public string GetDataString()
    {
        return primitive switch
        {
            Primitives.Void => "void",
            Primitives.Long => "long",
            Primitives.Integer => "int",
            Primitives.Short => "short",
            Primitives.Char => "char",
            Primitives.Double => "double",
            Primitives.Float => "float",
            Primitives.Boolean => "bool",
            _ => throw new ArgumentOutOfRangeException()
        } + (pointer ? "*" : "");
    }
}

public class FunctionPrototype
{
    public string Name { get; set; }
    public DataType ReturnType { get; set; }
    public List<DataType> Arguments { get; set; } = [];
    public bool IsVariadic { get; init; }
    //public Func<BlockContext, int>? ExtraArgsResolver { get; set; }
}
