using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RevZ.Core.AI.MCP;

namespace RevZ.Core.AI.Providers;

/// <summary>Communicates with providers implementing OpenAI's Responses API,
/// falling back to Chat Completions for compatible gateways that do not expose
/// <c>/responses</c>.</summary>
public sealed class OpenAiCompatibleAdapter(AiProviderDefinition definition) : ProviderHttpAdapter(definition)
{
    private bool? _responsesSupported;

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
                OwnedBy = model.OwnedBy,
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
        if (_responsesSupported != false)
        {
            try
            {
                var result = await CompleteResponsesAsync(messages, modelId, tools, cancellationToken, reasoningEffort)
                    .ConfigureAwait(false);
                _responsesSupported = true;
                return result;
            }
            catch (InvalidOperationException exception) when (IsUnsupportedResponsesEndpoint(exception))
            {
                // Several OpenAI-compatible providers still expose only Chat
                // Completions. Remember that capability for this adapter so a
                // 404 is not retried on every subsequent turn.
                _responsesSupported = false;
            }
        }

        return await CompleteChatCompletionsAsync(messages, modelId, tools, cancellationToken, reasoningEffort)
            .ConfigureAwait(false);
    }

    private async Task<AiCompletionResult> CompleteResponsesAsync(
        IReadOnlyList<AiMessage> messages,
        string modelId,
        IReadOnlyList<object> tools,
        CancellationToken cancellationToken,
        string? reasoningEffort)
    {
        var request = new Dictionary<string, object?>
        {
            ["model"] = modelId,
            ["input"] = messages.SelectMany(SerializeResponseInputs).ToArray(),
            ["store"] = false
        };
        if (tools.Count > 0)
            request["tools"] = tools.Select(SerializeResponseTool).ToArray();
        if (!string.IsNullOrWhiteSpace(reasoningEffort)
            && !string.Equals(reasoningEffort, "none", StringComparison.OrdinalIgnoreCase))
            request["reasoning"] = new { effort = reasoningEffort };

        var payload = await PostJsonAsync<object, OpenAiResponsesResponse>(
            ApiEndpoint("responses"), request, cancellationToken).ConfigureAwait(false);
        var calls = ParseResponseToolCalls(payload);
        var content = ReadResponseText(payload);
        var reasoning = ReadResponseReasoning(payload);
        var assistant = new AiMessage("assistant", content, calls,
            ReasoningContent: reasoning,
            ProviderContent: JsonSerializer.SerializeToElement(payload.Output));
        return new AiCompletionResult(CleanOutput(content), calls, assistant);
    }

    private async Task<AiCompletionResult> CompleteChatCompletionsAsync(
        IReadOnlyList<AiMessage> messages,
        string modelId,
        IReadOnlyList<object> tools,
        CancellationToken cancellationToken,
        string? reasoningEffort)
    {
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

        // SubQ forces temperature to 1, just ignore it
        if (definition.Id != "subq")
            request["temperature"] = 0.2;

        var payload = await PostJsonAsync<object, OpenAiCompletionResponse>(
            ApiEndpoint("chat/completions"), request, cancellationToken).ConfigureAwait(false);
        var message = payload.Choices.FirstOrDefault()?.Message ?? new OpenAiMessageDto();
        var calls = ParseToolCalls(message);
        var content = ReadTextContent(message.Content);
        var assistant = new AiMessage("assistant", content, calls,
            ReasoningContent: message.ReasoningContent, ProviderContent: message.Content);
        return new AiCompletionResult(CleanOutput(content), calls, assistant);
    }

    private static IEnumerable<object> SerializeResponseInputs(AiMessage message)
    {
        if (message.Role == "tool")
        {
            yield return new
            {
                type = "function_call_output",
                call_id = message.ToolCallId,
                output = message.Content
            };
            yield break;
        }

        if (message.ToolCalls is { Count: > 0 })
        {
            if (!string.IsNullOrWhiteSpace(message.Content))
                yield return new { role = message.Role, content = message.Content };
            foreach (var call in message.ToolCalls)
                yield return new
            {
                type = "function_call",
                call_id = call.Id,
                name = call.Name,
                arguments = call.Arguments.GetRawText()
            };
            yield break;
        }

        yield return new
        {
            role = message.Role,
            content = message.ProviderContent is { ValueKind: JsonValueKind.Array } blocks
                ? (object)blocks
                : message.Content
        };
    }

    private static object SerializeResponseTool(object tool)
    {
        var root = JsonSerializer.SerializeToElement(tool);
        if (!root.TryGetProperty("function", out var function))
            return tool;

        return new
        {
            type = "function",
            name = function.TryGetProperty("name", out var name) ? name.GetString() : null,
            description = function.TryGetProperty("description", out var description) ? description.GetString() : null,
            parameters = function.TryGetProperty("parameters", out var parameters) ? parameters.Clone() : default
        };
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

    private static IReadOnlyList<AiToolCall> ParseResponseToolCalls(OpenAiResponsesResponse response) =>
        response.Output
            .Where(item => string.Equals(item.Type, "function_call", StringComparison.OrdinalIgnoreCase)
                           && !string.IsNullOrWhiteSpace(item.Name))
            .Select(item => new AiToolCall(
                string.IsNullOrWhiteSpace(item.CallId) ? item.Id ?? Guid.NewGuid().ToString("N") : item.CallId,
                item.Name!,
                ParseResponseArguments(item.Arguments)))
            .ToArray();

    private static JsonElement ParseResponseArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return JsonSerializer.SerializeToElement(new { });
        try
        {
            using var document = JsonDocument.Parse(arguments);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(new { });
        }
    }

    private static string ReadResponseText(OpenAiResponsesResponse response) =>
        string.Concat(response.Output
            .Where(item => string.Equals(item.Type, "message", StringComparison.OrdinalIgnoreCase))
            .SelectMany(item => item.Content ?? [])
            .Where(content => string.Equals(content.Type, "output_text", StringComparison.OrdinalIgnoreCase)
                              || string.Equals(content.Type, "text", StringComparison.OrdinalIgnoreCase))
            .Select(content => content.Text ?? string.Empty));

    private static string? ReadResponseReasoning(OpenAiResponsesResponse response) =>
        string.Join("\n", response.Output
            .Where(item => string.Equals(item.Type, "reasoning", StringComparison.OrdinalIgnoreCase))
            .SelectMany(item => item.Summary ?? [])
            .Select(summary => summary.Text)
            .Where(text => !string.IsNullOrWhiteSpace(text)));

    private static bool IsUnsupportedResponsesEndpoint(InvalidOperationException exception) =>
        exception.Message.Contains("HTTP 404", StringComparison.OrdinalIgnoreCase)
        || exception.Message.Contains("HTTP 405", StringComparison.OrdinalIgnoreCase);

    private static bool IsFree(ModelDto model)
    {
        if (model.Cost is not { Count: > 0 } costs)
            return true;

        return costs.All(cost => !cost.Input.HasValue || cost.Input.Value == 0);
    }
}
