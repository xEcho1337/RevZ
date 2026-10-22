using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Revbro.Core.IR;

namespace Revbro.Core.AST;

public class ASTBuilder(Module mod, Func<ulong, string?>? resolveString = null)
{
    private readonly Module Mod = mod;

    private readonly Func<ulong, string?>? stringResolver = resolveString;

    private readonly SymbolTable _rootSyms = new(null);
    private readonly List<Node> _rootNodes = [];

    private Node Translate(SymbolTable syms, OperatorTarget target)
    {
        return target switch
        {
            TargetAbsolute t => new MemAddress(Translate(syms, t.Value)),
            TargetRegister t => Translate(syms, t.Value),
            TargetMemAddress t => new MemAddress(Translate(syms, t.Address)),

            _ => throw new Exception("unreachable"),
        };
    }

    private Node Translate(SymbolTable syms, Value val)
    {
        switch (val)
        {
            case Const v:
                if (v.Type is IntType { Size: TypeInfo.Bit8, Signed: false })
                    return new CharLiteral((byte)v.Immediate);
                else if (v.Type is IntType)
                    return new NumberLiteral(v.Immediate);
                else
                    goto default;

            case InitialRegisterValue v:
                {
                    // TODO: search for function params
                    var sym = syms.Get(v.GetNameVersion());
                    if (sym != null)
                    {
                        return new Identifier(sym);
                    }
                    else
                    {
                        sym = new(SymbolKind.Variable, v.GetNameVersion(), v.Type);
                        syms.Add(sym);
                        return new Identifier(sym);
                    }
                }

            case NamedValue v:
                {
                    var sym = syms.Get(v.GetNameVersion());
                    if (sym != null)
                        return new Identifier(sym);
                    else
                        throw new Exception($"Cannot find symbol {v.GetNameVersion()}");
                }

            default:
                throw new NotImplementedException($"{val.GetType().Name}: {val}");
        }
    }

    private Node TranslateArgument(SymbolTable syms, Value argument)
    {
        if (argument is Const { Immediate: >= 0 } constant
            && stringResolver?.Invoke((ulong)constant.Immediate) is { } text)
        {
            return new StringLiteral(text);
        }

        return Translate(syms, argument);
    }

    private Node Translate(SymbolTable syms, IR.Instruction instr)
    {
        switch (instr)
        {
            case Copy v:
                {
                    var val = Translate(syms, v.Src);
                    var sym = syms.Get(v.Result.GetNameVersion());

                    if (sym != null)
                    {
                        return new Assign(Translate(syms, v.Result), val);
                    }
                    else
                    {
                        sym = new(SymbolKind.Variable, v.Result.GetNameVersion(), v.Result.Type);
                        syms.Add(sym);
                        return new VarDecl(sym, val is Literal, val);
                    }

                }
            case Load v:
                {
                    var sym = syms.Get(v.Result.GetNameVersion());
                    if (sym != null)
                    {
                        return new Assign(Translate(syms, v.Result), Translate(syms, v.Address));
                    }
                    else
                    {
                        sym = new(SymbolKind.Variable, v.Result.GetNameVersion(), v.Result.Type);
                        syms.Add(sym);
                        return new VarDecl(sym, /*TODO:*/ false, Translate(syms, v.Address));
                    }
                }
            case Store v:
                return new Assign(
                    new MemAddress(Translate(syms, v.Address)),
                    Translate(syms, v.Data)
                );
            case Comparison v:
                {
                    Symbol sym = new(SymbolKind.Variable, v.Result.GetNameVersion(), v.Result.Type);
                    syms.Add(sym);
                    return new VarDecl(sym, true, new Condition(v.Op, Translate(syms, v.LHS), Translate(syms, v.RHS)));
                }
            case Call v:
                {
                    var arguments = v.Arguments
                        .Select(argument => TranslateArgument(syms, argument))
                        .ToImmutableArray();

                    if (v.FunctionTarget != null)
                        return new CallFunction(syms.Get(v.FunctionTarget.Name), null, arguments);

                    return new CallFunction(null, Translate(syms, v.Target), arguments);
                }
            case IR.BinaryOperation v:
                {
                    var sym = syms.Get(v.Result.GetNameVersion());
                    var node = new BinaryOperation(
                            v.Op,
                            Translate(syms, v.LHS),
                            Translate(syms, v.RHS)
                        );

                    if (sym != null)
                    {
                        return node;
                    }
                    else
                    {
                        sym = new(SymbolKind.Variable, v.Result.GetNameVersion(), v.Result.Type);
                        syms.Add(sym);
                        return new VarDecl(sym, /*TODO:*/ false, node);
                    }
                }
            case Branch v:
                {
                    Node node;
                    if (v.BlockTarget != null)
                        node = new Identifier(syms.GetOrAdd(new(SymbolKind.Label, v.BlockTarget.GetLabel(), new VoidType())));
                    else
                        node = Translate(syms, v.Target);

                    return new Goto(node);
                }
            case CBranch v:
                {
                    Node trueNode;
                    if (v.TrueTarget != null)
                        trueNode = new Identifier(syms.GetOrAdd(new(SymbolKind.Label, v.TrueTarget.GetLabel(), new VoidType())));
                    else
                        trueNode = new Goto(Translate(syms, v.Target));

                    Node? falseNode;
                    if (v.FalseTarget != null)
                        falseNode = new Identifier(syms.GetOrAdd(new(SymbolKind.Label, v.FalseTarget.GetLabel(), new VoidType())));
                    else
                        falseNode = null;

                    return new IfStmt(
                        Translate(syms, v.Cmp),
                        trueNode,
                        falseNode
                    );
                }

            case IR.Return:
                return new Return(null);

            case IR.Unreachable:
                return new Unreachable();

            default:
                throw new NotImplementedException($"{instr.GetType().Name}: {instr}");
        }
    }

    private void BuildFunc(IR.Function func)
    {
        SymbolTable syms = new(_rootSyms);
        foreach (var param in func.Parameters)
            syms.Add(new Symbol(SymbolKind.FunctionParam, param.Item2, param.Item1));

        List<Node> nodes = [];
        for (var blockIndex = 0; blockIndex < func.Blocks.Count; blockIndex++)
        {
            var block = func.Blocks[blockIndex];
            nodes.Add(
                new Label(
                    syms.GetOrAdd(new Symbol(SymbolKind.Label, block.GetLabel(), new VoidType()))
                )
            );

            nodes.AddRange(block.Instructions.Select(instr => Translate(syms, instr.Item1)));

            // A branch to the immediately following block is just a fall-through.
            if (blockIndex + 1 < func.Blocks.Count
                && block.Terminator.Item1 is Branch { BlockTarget: { } target }
                && ReferenceEquals(target, func.Blocks[blockIndex + 1]))
                continue;

            nodes.Add(Translate(syms, block.Terminator.Item1));
        }

        _rootNodes.Add(
            new Function(
                _rootSyms.Get(func.Name)!,
                func.Parameters,
                func.CallConv!,
                new Block(syms, nodes.ToImmutableArray())
            )
        );
    }

    public AST Build()
    {
        foreach (var func in Mod.Functions)
            _rootSyms.Add(new Symbol(SymbolKind.Function, func.Name, func.Type));

        foreach (var func in Mod.Functions)
            BuildFunc(func);

        return new AST(_rootSyms)
        {
            RootNodes = _rootNodes
        };
    }
}
