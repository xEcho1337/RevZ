using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace RevZ.Core.AI.MCP;

public sealed record AiToolCall(string Id, string Name, JsonElement Arguments);

public sealed class RevZToolRegistry
{
    private readonly RevZTools _tools = new();

    public IReadOnlyList<object> Definitions { get; } =
    [
        Tool("get_decompiled_function", "Get the decompiled C source of a function.", new { functionName = new { type = "string" } }),
        Tool("get_assembly", "Get assembly instructions for a function.", new { functionName = new { type = "string" }, limit = new { type = "integer" } }),
        Tool("list_functions", "List functions in the loaded binary.", new { }),
        Tool("get_current_function", "Get the function currently open in the decompiler editor.", new { }),
        Tool("get_current_file", "Get the currently opened file path.", new { }),
        Tool("rename_variable", "Rename a variable in a decompiled function.", new { functionName = new { type = "string" }, oldName = new { type = "string" }, newName = new { type = "string" } }),
        Tool("rename_function", "Rename a function in the decompiled AST.", new { oldName = new { type = "string" }, newName = new { type = "string" } })
    ];

    public static bool RequiresApproval(string name)
        => name is "rename_variable" or "rename_function";

    public Task<string> ExecuteAsync(AiToolCall call)
    {
        try
        {
            var args = call.Arguments;
            return Task.FromResult(call.Name switch
            {
                "get_decompiled_function" => _tools.GetDecompiledFunction(Required(args, "functionName")),
                "get_assembly" => _tools.GetAssembly(Required(args, "functionName"), Optional(args, "limit", 200)),
                "list_functions" => JsonSerializer.Serialize(_tools.ListFunctions()),
                "get_current_function" => _tools.GetCurrentFunction(),
                "get_current_file" => _tools.GetCurrentFile(),
                "rename_variable" => _tools.RenameVariable(Required(args, "functionName"), Required(args, "oldName"), Required(args, "newName")),
                "rename_function" => _tools.RenameFunction(Required(args, "oldName"), Required(args, "newName")),
                _ => $"Unknown tool '{call.Name}'."
            });
        }
        catch (Exception ex)
        {
            return Task.FromResult($"Tool '{call.Name}' failed: {ex.Message}");
        }
    }

    private static object Tool(string name, string description, object properties)
        => new
        {
            type = "function", 
            function = new
            {
                name, description, parameters = new
                {
                    type = "object", 
                    properties, additionalProperties = false
                }
            }
        };

    private static string Required(JsonElement args, string name)
        => args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : throw new ArgumentException($"Missing argument '{name}'.");

    private static int Optional(JsonElement args, string name, int fallback)
        => args.TryGetProperty(name, out var value) && value.TryGetInt32(out var result) ? result : fallback;
}
