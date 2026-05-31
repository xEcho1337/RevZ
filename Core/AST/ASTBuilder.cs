using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Revbro.Core.IR;

namespace Revbro.Core.AST;

public class ASTBuilder(Module mod)
{
    private readonly Module Mod = mod;

    private readonly List<Node> root_nodes = [];

    private static Node Translate(IR.Instruction instr)
    {
        switch (instr)
        {
            case IR.Return:
                return new Return(null);

            default:
                throw new NotImplementedException(instr.ToString());
        }
    }

    private void BuildFunc(IR.Function func)
    {
        List<Node> nodes = [];
        foreach (var block in func.Blocks)
        {
            foreach (var instr in block.Instructions)
                nodes.Add(Translate(instr.Item1));

            nodes.Add(Translate(block.Terminator.Item1));
        }

        root_nodes.Add(
            new Function(
                func.Name,
                func.Type,
                func.Parameters,
                func.CallConv!,
                new Block(nodes.ToImmutableArray())
            )
        );
    }

    public AST Build()
    {
        foreach (var func in Mod.Functions)
            BuildFunc(func);

        return new()
        {
            RootNodes = root_nodes,
        };
    }
}

