using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ModelContextProtocol.Server;
using Revbro.Core.AST;
using Revbro.Core.Decompilation;
using Revbro.Core.Decompilation.x86;
using Revbro.Core.Elf;
using Revbro.Core.Utils;

namespace Revbro.Core.AI.MCP;

[McpServerToolType]
public class RevbroTools
{
    private static Decompiler? _decompiler;

    public static void SetDecompiler(Decompiler decompiler) => _decompiler = decompiler;

    [McpServerTool]
    public string GetDecompiledFunction(string functionName)
    {
        var decompiler = RequireDecompiler(out var error);
        if (decompiler is null) return error;

        var function = decompiler.Ast.GetFunctionNode(functionName);
        if (function is null) return $"Function '{functionName}' was not found.";

        var builder = new SourceCodeBuilder
        {
            CIntTypes = decompiler.File.Architecture switch
            {
                ElfArch.x86 => CTypes.IntTypesX86,
                ElfArch.x64 => CTypes.IntTypesX64,
                _ => throw new NotSupportedException($"Architecture {decompiler.File.Architecture} is not supported.")
            }
        };
        return builder.Build(function);
    }

    [McpServerTool]
    public string GetAssembly(string functionName, int limit)
    {
        var decompiler = RequireDecompiler(out var error);
        if (decompiler is null) return error;
        var function = decompiler.File.Functions.FirstOrDefault(f => f.Name == functionName)
                       ?? decompiler.File.Functions.FirstOrDefault(f =>
                           decompiler.Ast.GetFunctionNode(f.Name)?.Symbol.Name == functionName);

        if (function is null) return $"Function '{functionName}' was not found.";
        if (!decompiler.Asm.TryGetValue(function, out var instructions))
            return $"Assembly for '{functionName}' is not available.";

        limit = Math.Clamp(limit, 1, 1000);
        var output = new StringBuilder();
        foreach (var instruction in instructions.Take(limit))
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

    [McpServerTool]
    public string RenameVariable(string functionName, string oldName, string newName)
    {
        var decompiler = RequireDecompiler(out var error);
        if (decompiler is null) return error;

        var function = decompiler.Ast.GetFunctionNode(functionName);

        if (function is null) return $"Function '{functionName}' was not found.";
        if (!SymbolRenamer.TryRename(function, oldName, newName, out var renamed, out error))
            return error;

        var index = decompiler.Ast.RootNodes.IndexOf(function);
        if (index < 0) return "Function is not part of the current AST.";
        decompiler.Ast.RootNodes[index] = renamed;
        return $"Renamed '{oldName}' to '{newName}' in function '{functionName}'.";
    }

    [McpServerTool]
    public string RenameFunction(string oldName, string newName)
    {
        var decompiler = RequireDecompiler(out var error);

        if (decompiler is null) return error;
        if (string.IsNullOrWhiteSpace(newName) || !IsIdentifier(newName))
            return "The new name must be a valid C identifier.";

        if (decompiler.Ast.GetFunctionNode(newName) is not null)
            return $"A function named '{newName}' already exists.";

        var function = decompiler.Ast.GetFunctionNode(oldName);
        if (function is null) return $"Function '{oldName}' was not found.";

        var renamed = function with { Symbol = function.Symbol with { Name = newName } };
        var index = decompiler.Ast.RootNodes.IndexOf(function);
        decompiler.Ast.RootNodes[index] = renamed;
        return $"Renamed function '{oldName}' to '{newName}'.";
    }

    [McpServerTool]
    public List<string> ListFunctions()
    {
        var decompiler = RequireDecompiler(out _);
        return decompiler?.Ast.RootNodes
            .OfType<Function>()
            .OrderBy(f => f.Symbol.Name)
            .Select(f => f.Symbol.Name)
            .ToList() ?? [];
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
