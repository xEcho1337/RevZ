using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.AST.ASTBuilder.Steps;

// Structuring can move an IR definition into a branch while a shared tail still uses it.
public sealed class HoistEscapingDeclarationsStep : IAstStep
{
    public void Run(AstFunctionContext context)
    {
        var visible = new HashSet<Symbol>();
        var declarations = new HashSet<Symbol>();
        var missing = new HashSet<Symbol>();
        InspectScope(context.Body);
        missing.IntersectWith(declarations);
        if (missing.Count == 0)
            return;

        var body = (BlockNode)Rewrite(context.Body);
        var locals = missing.OrderBy(symbol => symbol.Name, System.StringComparer.Ordinal)
            .Select(symbol => (Node)new VarDeclNode(symbol, false, new NumberLiteral(0)));
        context.Body = body with { Nodes = [.. locals, .. body.Nodes] };

        void InspectScope(Node statement)
        {
            var locals = new List<Symbol>();
            if (statement is BlockNode block)
                foreach (var child in block.Nodes)
                    InspectStatement(child, locals);
            else
                InspectStatement(statement, locals);
            visible.ExceptWith(locals);
        }

        void Read(Symbol symbol)
        {
            if (symbol.Kind == SymbolKind.Variable && !visible.Contains(symbol))
                missing.Add(symbol);
        }

        void InspectStatement(Node node, List<Symbol> locals)
        {
            Symbol? defined = null;
            switch (node)
            {
                case BlockNode:
                    InspectScope(node);
                    break;
                case IfStmtNode branch:
                    AstNodeAnalysis.VisitIdentifiers(branch.Condition, Read);
                    InspectScope(branch.True);
                    if (branch.False != null)
                        InspectScope(branch.False);
                    break;
                case WhileStmtNode loop:
                    AstNodeAnalysis.VisitIdentifiers(loop.Condition, Read);
                    InspectScope(loop.Body);
                    break;
                case VarDeclNode declaration:
                    AstNodeAnalysis.VisitIdentifiers(declaration.Value, Read);
                    defined = declaration.Symbol;
                    break;
                default:
                    AstNodeAnalysis.VisitIdentifiers(node, Read);
                    if (node is CallFunctionNode call)
                        defined = call.Result;
                    break;
            }
            if (defined != null)
            {
                declarations.Add(defined);
                if (visible.Add(defined))
                    locals.Add(defined);
            }
        }

        Node Rewrite(Node node) => node switch
        {
            VarDeclNode declaration when missing.Contains(declaration.Symbol)
                => new AssignNode(new IdentifierNode(declaration.Symbol), declaration.Value),
            CallFunctionNode { Result: { } result } call when missing.Contains(result)
                => new AssignNode(new IdentifierNode(result), call with { Result = null }),
            BlockNode block => block with { Nodes = block.Nodes.Select(Rewrite).ToImmutableArray() },
            IfStmtNode branch => branch with
            {
                True = Rewrite(branch.True),
                False = branch.False == null ? null : Rewrite(branch.False),
            },
            WhileStmtNode loop => loop with { Body = (BlockNode)Rewrite(loop.Body) },
            _ => node,
        };
    }
}
