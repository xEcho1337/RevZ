using System;
using System.Collections.Generic;
using Revbrrr.Core.Decompilation.Model;

namespace Revbrrr.Core.Decompilation.Function;

public enum DataType { String, Integer, Pointer, FileStream }

public class FunctionPrototype
{
    public string Name { get; set; }
    public DataType ReturnType { get; set; }
    public List<DataType> Arguments { get; set; } = [];
    public bool IsVariadic { get; init; }
    public Func<BlockContext, int>? ExtraArgsResolver { get; set; }
}