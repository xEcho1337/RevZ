using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ModelContextProtocol.Server;
using RevZ.Core.AST;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf;
using RevZ.Core.Utils;

namespace RevZ.Core.AI.MCP;

[McpServerToolType]
public class RevZTools
{
    private static readonly object MutationGate = new();
    private static Decompiler? _decompiler;
    public static event Action<string>? FunctionChanged;
    public static event Action<string, string>? FunctionRenamed;

    public static void NotifyFunctionRenamed(string oldName, string newName)
        => FunctionRenamed?.Invoke(oldName, newName);

    public static void SetDecompiler(Decompiler decompiler) => _decompiler = decompiler;

    [McpServerTool(Name = "get_decompiled_function")]
    public string GetDecompiledFunction(string functionName)
    {
        var decompiler = RequireDecompiler(out var error);
        if (decompiler is null) return error;

        var function = decompiler.Ast.GetFunctionNode(functionName);
        if (function is null) return $"Function '{functionName}' was not found.";

        var builder = new SourceCodeBuilder
        {
            Settings = new SourceCodeBuilderSettings
            {
                StackRenames = decompiler.StackRenames.TryGetValue(functionName, out var stackRenames)
                    ? stackRenames
                    : null
            },
            CIntTypes = decompiler.File.Architecture switch
            {
                ElfArch.x86 => CTypes.IntTypesX86,
                ElfArch.x64 => CTypes.IntTypesX64,
                _ => throw new NotSupportedException($"Architecture {decompiler.File.Architecture} is not supported.")
            }
        };
        return builder.Build(function);
    }

    [McpServerTool(Name = "get_assembly")]
    public string GetAssembly(string functionName, int limit = 200, int offset = 0)
    {
        var decompiler = RequireDecompiler(out var error);
        if (decompiler is null) return error;
        var function = decompiler.File.Functions.FirstOrDefault(f => f.Name == functionName)
                       ?? decompiler.File.Functions.FirstOrDefault(f =>
                           decompiler.Ast.GetFunctionNode(f.Name)?.Symbol.Name == functionName);

        if (function is null) return $"Function '{functionName}' was not found.";
        if (!decompiler.Asm.TryGetValue(function, out var instructions))
            return $"Assembly for '{functionName}' is not available.";

        offset = Math.Clamp(offset, 0, instructions.Length);
        limit = Math.Clamp(limit, 1, 1000);

        var output = new StringBuilder();
        foreach (var instruction in instructions.Skip(offset).Take(limit))
        {
            output.Append($"0x{instruction.Address:X}: {instruction.Mnemonic}");
            if (instruction.Operands.Length > 0)
                output.Append(' ').Append(string.Join(", ", instruction.Operands.Select(OperandFormatter.Format)));
            if (!string.IsNullOrWhiteSpace(instruction.Comment))
                output.Append(" ; ").Append(instruction.Comment);
            output.AppendLine();
        }
        return output.ToString();
    }

    [McpServerTool(Name = "rename_variable")]
    public string RenameVariable(string functionName, string oldName, string newName)
    {
        lock (MutationGate)
            return RenameVariableCore(functionName, oldName, newName);
    }

    private static string RenameVariableCore(string functionName, string oldName, string newName)
    {
        var decompiler = RequireDecompiler(out var error);
        if (decompiler is null) throw new InvalidOperationException(error);

        var function = decompiler.Ast.GetFunctionNode(functionName);

        if (function is null)
            throw new InvalidOperationException($"Function '{functionName}' was not found.");
        if (TryRenameStackVariable(decompiler, function, functionName, oldName, newName, out var stackResult))
        {
            if (!stackResult.StartsWith("Renamed '", StringComparison.Ordinal))
                throw new InvalidOperationException(stackResult);
            return stackResult;
        }
        if (!SymbolRenamer.TryRename(function, oldName, newName, out var renamed, out error))
            throw new InvalidOperationException(error);

        var index = decompiler.Ast.RootNodes.IndexOf(function);
        if (index < 0)
            throw new InvalidOperationException("Function is not part of the current AST.");
        decompiler.Ast.RootNodes[index] = renamed;
        FunctionChanged?.Invoke(functionName);
        return $"Renamed '{oldName}' to '{newName}' in function '{functionName}'.";
    }

    private static bool TryRenameStackVariable(Decompiler decompiler, Function function, string functionName,
        string oldName, string newName, out string result)
    {
        result = string.Empty;
        var renames = decompiler.StackRenames.TryGetValue(functionName, out var existing) ? existing : null;
        var original = renames?.FirstOrDefault(pair => pair.Value == oldName).Key ?? oldName;
        if (!original.StartsWith("stack_", StringComparison.Ordinal) || !ContainsStackName(function.Body, original))
            return false;

        if (string.IsNullOrWhiteSpace(newName) || !IsIdentifier(newName))
        {
            result = "The name must be a valid C identifier.";
            return true;
        }

        var nameTaken = SymbolRenamer.IsRenameable(function, newName)
                        || ContainsStackName(function.Body, newName)
                        || (renames?.Any(pair => pair.Key != original && pair.Value == newName) ?? false);
        if (nameTaken)
        {
            result = $"A variable named '{newName}' already exists.";
            return true;
        }

        if (renames is null)
            decompiler.StackRenames[functionName] = renames = [];
        renames[original] = newName;
        FunctionChanged?.Invoke(functionName);
        result = $"Renamed '{oldName}' to '{newName}' in function '{functionName}'.";
        return true;
    }

    private static bool ContainsStackName(Node node, string name)
    {
        if (node is StackSlot slot && StackSlot.TryGetName(slot.Address, out var direct) && direct == name)
            return true;
        if (node is MemAddress address && StackSlot.TryGetName(address.Value, out var memory) && memory == name)
            return true;
        if (node is BinaryOperation binary && StackSlot.TryGetName(binary, out var expression) && expression == name)
            return true;

        return node switch
        {
            Block block => block.Nodes.Any(child => ContainsStackName(child, name)),
            VarDecl declaration => ContainsStackName(declaration.Value, name),
            Assign assign => ContainsStackName(assign.Lhs, name) || ContainsStackName(assign.Rhs, name),
            Condition condition => ContainsStackName(condition.Lhs, name) || ContainsStackName(condition.Rhs, name),
            BinaryOperation binaryNode => ContainsStackName(binaryNode.Lhs, name) || ContainsStackName(binaryNode.Rhs, name),
            IfStmt statement => ContainsStackName(statement.Condition, name)
                                || ContainsStackName(statement.True, name)
                                || (statement.False is not null && ContainsStackName(statement.False, name)),
            WhileStmt loop => (loop.Condition is not null && ContainsStackName(loop.Condition, name))
                              || ContainsStackName(loop.Body, name),
            LogicalNot logical => ContainsStackName(logical.Value, name),
            CallFunction call => (call.Node is not null && ContainsStackName(call.Node, name))
                                 || call.Arguments.Any(argument => ContainsStackName(argument, name)),
            Return ret => ret.Value is not null && ContainsStackName(ret.Value, name),
            Goto go => ContainsStackName(go.Node, name),
            MemAddress memoryNode => ContainsStackName(memoryNode.Value, name),
            StackSlot slotNode => ContainsStackName(slotNode.Address, name),
            _ => false
        };
    }

    [McpServerTool(Name = "rename_function")]
    public string RenameFunction(string oldName, string newName)
    {
        lock (MutationGate)
            return RenameFunctionCore(oldName, newName);
    }

    private static string RenameFunctionCore(string oldName, string newName)
    {
        var decompiler = RequireDecompiler(out var error);

        if (decompiler is null) return error;
        if (!decompiler.RenameFunction(oldName, newName, out error))
            return error;

        NotifyFunctionRenamed(oldName, newName);
        return $"Renamed function '{oldName}' to '{newName}'.";
    }

    [McpServerTool(Name = "list_functions")]
    public List<string> ListFunctions()
    {
        var decompiler = RequireDecompiler(out _);
        return decompiler?.Ast.RootNodes
            .OfType<Function>()
            .OrderBy(f => f.Symbol.Name)
            .Select(f => f.Symbol.Name)
            .ToList() ?? [];
    }

    [McpServerTool(Name = "get_current_function")]
    public string GetCurrentFunction()
    {
        var decompiler = RequireDecompiler(out var error);
        if (decompiler is null)
            return error;

        return string.IsNullOrWhiteSpace(decompiler.CurrentFunctionName)
            ? "No decompiled function is currently open in the editor."
            : $"The function currently open in the decompiler editor is '{decompiler.CurrentFunctionName}'.";
    }

    [McpServerTool(Name = "get_current_file")]
    public string GetCurrentFile()
    {
        var decompiler = RequireDecompiler(out var error);
        return decompiler is null ? error : decompiler.File.Path;
    }
    
    private static Decompiler? RequireDecompiler(out string error)
    {
        error = _decompiler is null
            ? "No binary is currently loaded."
            : string.Empty;
        return _decompiler;
    }

    private static bool IsIdentifier(string value)
        => !string.IsNullOrWhiteSpace(value)
           && (char.IsLetter(value[0]) || value[0] == '_')
           && value.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_');
}
