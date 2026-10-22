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

    private readonly SymbolTable root_syms = new(null);
    private readonly List<Node> root_nodes = [];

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
                    Node true_node;
                    if (v.TrueTarget != null)
                        true_node = new Identifier(syms.GetOrAdd(new(SymbolKind.Label, v.TrueTarget.GetLabel(), new VoidType())));
                    else
                        true_node = new Goto(Translate(syms, v.Target));

                    Node? false_node;
                    if (v.FalseTarget != null)
                        false_node = new Identifier(syms.GetOrAdd(new(SymbolKind.Label, v.FalseTarget.GetLabel(), new VoidType())));
                    else
                        false_node = null;

                    return new IfStmt(
                        Translate(syms, v.Cmp),
                        true_node,
                        false_node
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
        SymbolTable syms = new(root_syms);
        foreach (var param in func.Parameters)
            syms.Add(new(SymbolKind.FunctionParam, param.Item2, param.Item1));

        List<Node> nodes = [];
        foreach (var block in func.Blocks)
        {
            nodes.Add(
                new Label(
                    syms.GetOrAdd(new(SymbolKind.Label, block.GetLabel(), new VoidType()))
                )
            );

            foreach (var instr in block.Instructions)
                nodes.Add(Translate(syms, instr.Item1));

            nodes.Add(Translate(syms, block.Terminator.Item1));
        }

        root_nodes.Add(
            new Function(
                root_syms.Get(func.Name)!,
                func.Parameters,
                func.CallConv!,
                new Block(syms, nodes.ToImmutableArray())
            )
        );
    }

    public AST Build()
    {
        foreach (var func in Mod.Functions)
            root_syms.Add(new(SymbolKind.Function, func.Name, func.Type));

        foreach (var func in Mod.Functions)
            BuildFunc(func);

        return new(root_syms)
        {
            RootNodes = root_nodes,
        };
    }
}
