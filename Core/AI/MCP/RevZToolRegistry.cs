using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;

namespace RevZ.Core.AI.MCP;

public sealed record AiToolCall(string Id, string Name, JsonElement Arguments);

public sealed class RevZToolRegistry
{
    private readonly Dictionary<string, AIFunction> _tools;

    public RevZToolRegistry()
    {
        var target = new RevZTools();
        _tools = typeof(RevZTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Where(method => method.IsDefined(typeof(McpServerToolAttribute)))
            .Select(method => AIFunctionFactory.Create(method, method.IsStatic ? null : target,
                new AIFunctionFactoryOptions
                {
                    Name = method.GetCustomAttribute<McpServerToolAttribute>()!.Name
                }))
            .ToDictionary(tool => tool.Name, StringComparer.Ordinal);

        Definitions = _tools.Values.Select(tool => (object)new
        {
            type = "function",
            function = new
            {
                name = tool.Name,
                description = tool.Description,
                parameters = tool.JsonSchema
            }
        }).ToArray();
    }

    public IReadOnlyList<object> Definitions { get; }

    public async Task<string> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_tools.TryGetValue(call.Name, out var tool))
            return $"Unknown tool '{call.Name}'.";

        try
        {
            if (call.Arguments.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Tool arguments must be a JSON object.");

            var arguments = new AIFunctionArguments();
            foreach (var property in call.Arguments.EnumerateObject())
                arguments.Add(property.Name, property.Value);

            var result = await tool.InvokeAsync(arguments, cancellationToken);
            return result switch
            {
                string text => text,
                JsonElement { ValueKind: JsonValueKind.String } text => text.GetString() ?? string.Empty,
                null => string.Empty,
                _ => JsonSerializer.Serialize(result)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return $"Tool '{call.Name}' failed: {ex.Message}";
        }
    }
}
