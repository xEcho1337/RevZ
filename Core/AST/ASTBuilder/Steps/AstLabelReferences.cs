using System.Collections.Generic;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal static class AstLabelReferences
{
    public static Dictionary<Symbol, int> Collect(Node node)
    {
        var references = new Dictionary<Symbol, int>();
        var pending = new Stack<Node?>();
        pending.Push(node);

        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case null:
                    continue;
                case GotoNode { Node: IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier }:
                    Add(identifier.Symbol);
                    continue;
                case GotoNode @goto:
                    pending.Push(@goto.Node);
                    continue;
                case IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier:
                    Add(identifier.Symbol);
                    continue;
                case IfStmtNode statement:
                    PushBranch(statement.False);
                    PushBranch(statement.True);
                    continue;
                case BlockNode block:
                    for (var index = block.Nodes.Length - 1; index >= 0; index--)
                        pending.Push(block.Nodes[index]);
                    continue;
                case WhileStmtNode loop:
                    pending.Push(loop.Body);
                    continue;
            }
        }

        return references;

        void PushBranch(Node? branch)
        {
            if (branch is IdentifierNode { Symbol.Kind: SymbolKind.Label } identifier)
                Add(identifier.Symbol);
            else if (branch != null)
                pending.Push(branch);
        }

        void Add(Symbol symbol)
            => references[symbol] = references.GetValueOrDefault(symbol) + 1;
    }
}
