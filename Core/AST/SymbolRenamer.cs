using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RevZ.Core.AST;

public static class SymbolRenamer
{
    public static bool IsRenameable(FunctionNode functionNode, string name)
    {
        var symbols = new HashSet<Symbol>();
        Collect(functionNode.Body, symbols);
        return symbols.Any(s => s.Name == name &&
                               s.Kind is SymbolKind.Variable or SymbolKind.FunctionParam);
    }

    public static bool TryRename(FunctionNode functionNode, string oldName, string newName, out FunctionNode renamed, out string error)
    {
        renamed = functionNode;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(newName) || !IsIdentifier(newName))
        {
            error = "The name must be a valid C identifier.";
            return false;
        }

        var symbols = new HashSet<Symbol>();
        Collect(functionNode.Body, symbols);

        var matches = symbols.Where(s => s.Name == oldName &&
                                         s.Kind is SymbolKind.Variable or SymbolKind.FunctionParam).ToArray();
        if (matches.Length == 0)
        {
            error = $"Variable '{oldName}' was not found.";
            return false;
        }

        if (symbols.Any(s => s.Name == newName && s.Name != oldName &&
                             s.Kind is SymbolKind.Variable or SymbolKind.FunctionParam))
        {
            error = $"A variable named '{newName}' already exists.";
            return false;
        }

        var oldSymbol = matches[0];
        var replacement = oldSymbol with { Name = newName };
        var parameters = functionNode.Parameters.Select(p => p.Item2 == oldName
            ? (p.Item1, newName)
            : p).ToImmutableArray();
        renamed = functionNode with { Parameters = parameters, Body = ReplaceBlock(functionNode.Body, oldSymbol, replacement) };
        return true;
    }

    public static bool TryRenameFunction(Ast ast, string oldName, string newName, out string error)
    {
        error = string.Empty;
        var function = ast.GetFunctionNode(oldName);
        if (function is null)
        {
            error = $"Function '{oldName}' was not found.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(newName) || !IsIdentifier(newName))
        {
            error = "The name must be a valid C identifier.";
            return false;
        }

        if (ast.GetFunctionNode(newName) is not null)
        {
            error = $"A function named '{newName}' already exists.";
            return false;
        }

        var replacement = function.Symbol with { Name = newName };
        ast.RootNodes = ast.RootNodes
            .Select(node => Replace(node, function.Symbol, replacement))
            .ToList();
        return true;
    }

    private static bool IsIdentifier(string value)
        => (char.IsLetter(value[0]) || value[0] == '_')
           && value.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_');

    private static void Collect(Node node, HashSet<Symbol> symbols)
    {
        switch (node)
        {
            case IdentifierNode identifier:
                symbols.Add(identifier.Symbol); break;
            case BlockNode block:
                foreach (var child in block.Nodes) Collect(child, symbols);
                break;
            case VarDeclNode decl:
                symbols.Add(decl.Symbol); Collect(decl.Value, symbols); break;
            case AssignNode assign:
                Collect(assign.Lhs, symbols); Collect(assign.Rhs, symbols); break;
            case IfStmtNode stmt:
                Collect(stmt.Condition, symbols); Collect(stmt.True, symbols);
                if (stmt.False != null) Collect(stmt.False, symbols); break;
            case WhileStmtNode loop:
                if (loop.Condition != null) Collect(loop.Condition, symbols);
                Collect(loop.Body, symbols); break;
            case ConditionalExpressionNode conditional:
                Collect(conditional.Condition, symbols);
                Collect(conditional.True, symbols);
                Collect(conditional.False, symbols);
                break;
            case CastNode cast:
                Collect(cast.Value, symbols);
                break;
            case ConditionNode condition:
                Collect(condition.Lhs, symbols); Collect(condition.Rhs, symbols); break;
            case BinaryOperationNode binary:
                Collect(binary.Lhs, symbols); Collect(binary.Rhs, symbols); break;
            case LogicalNotNode logical: Collect(logical.Value, symbols); break;
            case CallFunctionNode call:
                if (call.Result != null) symbols.Add(call.Result);
                if (call.Node != null) Collect(call.Node, symbols);
                foreach (var arg in call.Arguments) Collect(arg, symbols); break;
            case ReturnNode { Value: not null } ret: Collect(ret.Value, symbols); break;
            case GotoNode go: Collect(go.Node, symbols); break;
            case MemAddressNode address: Collect(address.Value, symbols); break;
            case StackSlotNode slot: Collect(slot.Address, symbols); break;
        }
    }

    private static BlockNode ReplaceBlock(BlockNode blockNode, Symbol oldSymbol, Symbol replacement)
        => blockNode with { Nodes = blockNode.Nodes.Select(n => Replace(n, oldSymbol, replacement)).ToImmutableArray() };

    private static Node Replace(Node node, Symbol oldSymbol, Symbol replacement)
        => node switch
        {
            FunctionNode function => function with
            {
                Symbol = SameSymbol(function.Symbol, oldSymbol) ? replacement : function.Symbol,
                Body = ReplaceBlock(function.Body, oldSymbol, replacement)
            },
            IdentifierNode id when SameSymbol(id.Symbol, oldSymbol) => id with
            {
                Symbol = replacement
            },
            VarDeclNode decl => decl with {
                Symbol = SameSymbol(decl.Symbol, oldSymbol) ? replacement : decl.Symbol,
                Value = Replace(decl.Value, oldSymbol, replacement)
                
            },
            AssignNode assign => assign with
            {
                Lhs = Replace(assign.Lhs, oldSymbol, replacement),
                Rhs = Replace(assign.Rhs, oldSymbol, replacement)
            },
            ConditionalExpressionNode conditional => conditional with
            {
                Condition = Replace(conditional.Condition, oldSymbol, replacement),
                True = Replace(conditional.True, oldSymbol, replacement),
                False = Replace(conditional.False, oldSymbol, replacement),
            },
            CastNode cast => cast with { Value = Replace(cast.Value, oldSymbol, replacement) },
            ConditionNode condition => condition with
            {
                Lhs = Replace(condition.Lhs, oldSymbol, replacement),
                Rhs = Replace(condition.Rhs, oldSymbol, replacement)
            },
            BinaryOperationNode binary => binary with
            {
                Lhs = Replace(binary.Lhs, oldSymbol, replacement),
                Rhs = Replace(binary.Rhs, oldSymbol, replacement)
            },
            IfStmtNode stmt => stmt with
            {
                Condition = Replace(stmt.Condition, oldSymbol, replacement),
                True = Replace(stmt.True, oldSymbol, replacement),
                False = stmt.False == null ? null : Replace(stmt.False, oldSymbol, replacement)
            },
            WhileStmtNode loop => loop with
            {
                Condition = loop.Condition == null ? null : Replace(loop.Condition, oldSymbol, replacement),
                Body = ReplaceBlock(loop.Body, oldSymbol, replacement)
            },
            LogicalNotNode logical => logical with
            {
                Value = Replace(logical.Value, oldSymbol, replacement)
            },
            CallFunctionNode call => call with
            {
                Result = call.Result is not null && SameSymbol(call.Result, oldSymbol) ? replacement : call.Result,
                Node = call.Node == null ? null : Replace(call.Node, oldSymbol, replacement),
                Arguments = call.Arguments.Select(a => Replace(a, oldSymbol, replacement)).ToImmutableArray()
            },
            ReturnNode ret => ret with
            {
                Value = ret.Value == null ? null : Replace(ret.Value, oldSymbol, replacement)
            },
            GotoNode go => go with
            {
                Node = Replace(go.Node, oldSymbol, replacement)
            },
            MemAddressNode address => address with
            {
                Value = Replace(address.Value, oldSymbol, replacement)
            },
            StackSlotNode slot => slot with
            {
                Address = Replace(slot.Address, oldSymbol, replacement)
            },
            BlockNode nested => ReplaceBlock(nested, oldSymbol, replacement),
            _ => node
        };

    private static bool SameSymbol(Symbol left, Symbol right)
        => ReferenceEquals(left, right) || left.Equals(right);
}
