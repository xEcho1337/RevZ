using System;
using System.Collections.Generic;
using System.Linq;
using RevZ.Core.IR;

namespace RevZ.Core.AST;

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
    private readonly Dictionary<string, Symbol> symbolsByName = [];
    private readonly Dictionary<string, Symbol> aliasesByName = [];

    public SymbolTable? Previous { get; init; } = previous;

    public void Add(Symbol sym)
    {
        if (!symbols.Add(sym))
            return;

        symbolsByName.TryAdd(sym.Name, sym);
    }

    public Symbol? Get(string name)
    {
        if (symbolsByName.TryGetValue(name, out var symbol))
            return symbol;

        if (aliasesByName.TryGetValue(name, out symbol))
            return symbol;

        if (Previous != null)
            return Previous.Get(name);

        return null;
    }

    public void AddAlias(string name, Symbol symbol)
        => aliasesByName.TryAdd(name, symbol);

    public bool ContainsLocal(string name)
        => symbolsByName.ContainsKey(name);

    public Symbol GetOrAdd(Symbol sym)
    {
        var sGet = Get(sym.Name);
        if (sGet != null)
            return sGet;

        Add(sym);
        return sym;
    }
}
