using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RevZ.Core.AI.MCP;

namespace RevZ.Core.AI.Providers;

public sealed class AnthropicAdapter : ProviderHttpAdapter
{
    public AnthropicAdapter(AiProviderDefinition definition) : base(definition)
    {
        Http.DefaultRequestHeaders.Authorization = null;
        if (!string.IsNullOrWhiteSpace(definition.ApiKey))
            Http.DefaultRequestHeaders.Add("x-api-key", definition.ApiKey);
        Http.DefaultRequestHeaders.TryAddWithoutValidation("anthropic-version", "2023-06-01");
    }

    public override async Task<IReadOnlyList<AiModel>> DiscoverModelsAsync(CancellationToken cancellationToken = default)
    {
        if (!Definition.DiscoverModels)
            return [];

        var payload = await GetJsonAsync<ModelListResponse>(ApiEndpoint("models"), cancellationToken);

        return payload.Data
            .Where(model => !string.IsNullOrWhiteSpace(model.Id))
            .Select(model => new AiModel
            {
                Id = model.Id,
                ProviderId = Definition.Id,
                ProviderName = Definition.Name,
                DisplayName = model.DisplayName,
                OwnedBy = model.OwnedBy,
                IsFree = false
            })
            .ToArray();
    }

    public override async Task<AiCompletionResult> CompleteAsync(
        IReadOnlyList<AiMessage> messages,
        string model,
        IReadOnlyList<object> tools,
        Action<AiActivity>? activityReported = null,
        CancellationToken cancellationToken = default,
        string? reasoningEffort = null)
    {
        var system = messages.FirstOrDefault(message => message.Role == "system")?.Content;
        var request = new Dictionary<string, object?>
        {
            ["model"] = SplitModel(model, Definition.Id).ModelId,
            ["max_tokens"] = 4096,
            ["messages"] = messages.Where(message => message.Role != "system").Select(SerializeMessage).ToArray()
        };
        if (system is not null)
            request["system"] = system;
        if (tools.Count > 0)
            request["tools"] = tools.Select(SerializeTool).ToArray();
        if (reasoningEffort is not null)
            request["output_config"] = new { effort = reasoningEffort };

        var payload = await PostJsonAsync<object, AnthropicCompletionResponse>(
            ApiEndpoint("messages"), request, cancellationToken);
        var content = payload.Content
            .Where(part => part.Type == "text")
            .Select(part => part.Text)
            .Where(text => !string.IsNullOrEmpty(text))
            .ToArray();
        var calls = ParseToolCalls(payload.Content);
        var output = string.Join(string.Empty, content);
        return new AiCompletionResult(CleanOutput(output), calls, new AiMessage("assistant", output, calls));
    }

    private static object SerializeMessage(AiMessage message)
    {
        if (message.Role == "tool")
        {
            return new
            {
                role = "user",
                content = new[] { new { type = "tool_result", tool_use_id = message.ToolCallId, content = message.Content } }
            };
        }

        if (message.ToolCalls is { Count: > 0 })
        {
            var blocks = new List<object>();
            if (!string.IsNullOrWhiteSpace(message.Content))
                blocks.Add(new { type = "text", text = message.Content });
            blocks.AddRange(message.ToolCalls.Select(call => (object)new
            {
                type = "tool_use",
                id = call.Id,
                name = call.Name,
                input = call.Arguments
            }));
            return new { role = "assistant", content = blocks };
        }

        return new { role = message.Role, content = message.Content };
    }

    private static object SerializeTool(object tool)
    {
        var element = JsonSerializer.SerializeToElement(tool);
        var function = element.GetProperty("function");
        return new
        {
            name = function.GetProperty("name").GetString(),
            description = function.GetProperty("description").GetString(),
            input_schema = function.GetProperty("parameters")
        };
    }

    private static IReadOnlyList<AiToolCall> ParseToolCalls(IEnumerable<AnthropicContentBlockDto> content)
    {
        return content
            .Where(part => part.Type == "tool_use")
            .Select(part => new AiToolCall(
                string.IsNullOrWhiteSpace(part.Id) ? Guid.NewGuid().ToString("N") : part.Id,
                part.Name ?? string.Empty,
                part.Input.ValueKind == JsonValueKind.Undefined ? JsonSerializer.SerializeToElement(new { }) : part.Input))
            .ToArray();
    }
}
