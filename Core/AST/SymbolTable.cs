using System;
using System.Collections.Generic;
using Revbro.Core.IR;

namespace Revbro.Core.AST;

public class SymbolAlreadyExistException(Symbol sym) : Exception($"Symbol {sym.Name} already exist")
{ }

public enum SymbolKind
{
    Function,
    FunctionParam,
    Variable,

    Label,
}

public record Symbol(SymbolKind Kind, string Name, TypeInfo Type);

public class SymbolTable(SymbolTable? previous)
{
    private readonly HashSet<Symbol> symbols = [];

    public SymbolTable? Previous { get; init; } = previous;

    public void Add(Symbol sym)
    {
        if (!symbols.Add(sym))
            return;
            // throw new SymbolAlreadyExistException(sym);
    }

    public Symbol? Get(string name)
    {
        foreach (var sym in symbols)
        {
            if (sym.Name == name)
                return sym;
        }

        if (Previous != null)
            return Previous.Get(name);

        return null;
    }

    // Used for labels. If we remove them this is unnecessary.
    public Symbol GetOrAdd(Symbol sym)
    {
        var s_get = Get(sym.Name);
        if (s_get != null)
            return s_get;

        Add(sym);
        return sym;
    }
}
