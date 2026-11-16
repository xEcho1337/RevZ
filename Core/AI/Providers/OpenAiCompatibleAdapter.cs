using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RevZ.Core.AI.MCP;

namespace RevZ.Core.AI.Providers;

/// <summary>Communicates with providers implementing the OpenAI chat protocol.</summary>
public sealed class OpenAiCompatibleAdapter(AiProviderDefinition definition) : ProviderHttpAdapter(definition)
{
    public override async Task<IReadOnlyList<AiModel>> DiscoverModelsAsync(CancellationToken cancellationToken = default)
    {
        if (!Definition.DiscoverModels)
            return [];

        var payload = await GetJsonAsync<ModelListResponse>(ApiEndpoint("models"), cancellationToken);

        return payload.Data
            .Where(model => !string.IsNullOrWhiteSpace(model.Id))
            .Where(model => model.Enabled != false && model.Archived != true)
            .Where(model => model.Capabilities?.CompletionChat != false
                            && model.Capabilities?.FunctionCalling != false)
            .Where(model => !Definition.FreeModelsOnly || IsFree(model))
            .Select(model => new AiModel
            {
                Id = model.Id,
                ProviderId = Definition.Id,
                ProviderName = Definition.Name,
                DisplayName = model.Name,
                IsFree = IsFree(model)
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
        var modelId = SplitModel(model, Definition.Id).ModelId;
        var request = new Dictionary<string, object?>
        {
            ["model"] = modelId,
            ["messages"] = messages.Select(SerializeMessage).ToArray(),
            ["stream"] = false
        };
        if (tools.Count > 0)
        {
            request["tools"] = tools;
            request["tool_choice"] = "auto";
        }
        if (reasoningEffort is not null)
        {
            var deepSeek = string.Equals(Definition.Id, "deepseek", StringComparison.OrdinalIgnoreCase);
            if (deepSeek)
                request["thinking"] = new { type = reasoningEffort == "none" ? "disabled" : "enabled" };
            request["reasoning_effort"] = reasoningEffort;
        }
        // Reasoning models may reject temperature even when the effort is omitted.
        if (ReasoningEfforts.ForModel(Definition, modelId).Count == 0)
            request["temperature"] = 0.1;

        var payload = await PostJsonAsync<object, OpenAiCompletionResponse>(
            ApiEndpoint("chat/completions"), request, cancellationToken);
        var message = payload.Choices.FirstOrDefault()?.Message ?? new OpenAiMessageDto();
        var calls = ParseToolCalls(message);
        var content = ReadTextContent(message.Content);
        var assistant = new AiMessage("assistant", content, calls,
            ReasoningContent: message.ReasoningContent, ProviderContent: message.Content);
        return new AiCompletionResult(CleanOutput(content), calls, assistant);
    }

    private static object SerializeMessage(AiMessage message)
    {
        var result = new Dictionary<string, object?>
        {
            ["role"] = message.Role,
            ["content"] = message.ProviderContent is { ValueKind: JsonValueKind.Array } blocks
                ? blocks : message.Content
        };
        if (message.Role == "tool")
            result["tool_call_id"] = message.ToolCallId;
        if (message.ReasoningContent is not null)
            result["reasoning_content"] = message.ReasoningContent;
        if (message.ToolCalls is { Count: > 0 })
            result["tool_calls"] = message.ToolCalls.Select(call => new
            {
                id = call.Id,
                type = "function",
                function = new { name = call.Name, arguments = call.Arguments.GetRawText() }
            }).ToArray();
        return result;
    }

    private static string ReadTextContent(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String)
            return content.GetString() ?? string.Empty;
        if (content.ValueKind != JsonValueKind.Array)
            return string.Empty;
        return string.Concat(content.EnumerateArray()
            .Where(part => part.TryGetProperty("type", out var type) && type.GetString() == "text")
            .Select(part => part.TryGetProperty("text", out var text) ? text.GetString() : null));
    }

    private static IReadOnlyList<AiToolCall> ParseToolCalls(OpenAiMessageDto message)
    {
        if (message.ToolCalls is not { Count: > 0 } calls)
            return [];

        return calls
            .Where(call => call.Function is not null)
            .Select(call => new AiToolCall(
                string.IsNullOrWhiteSpace(call.Id) ? Guid.NewGuid().ToString("N") : call.Id,
                call.Function.Name,
                ParseArguments(call.Function.Arguments)))
            .ToArray();
    }

    private static bool IsFree(ModelDto model)
    {
        if (model.Cost is not { Count: > 0 } costs)
            return true;

        return costs.All(cost => !cost.Input.HasValue || cost.Input.Value == 0);
    }
}
