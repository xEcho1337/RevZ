using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Revbro.Core.AI.MCP;

namespace Revbro.Core.AI.Providers;

/// <summary>Communicates with providers implementing the OpenAI chat protocol.</summary>
public sealed class OpenAiCompatibleAdapter : ProviderHttpAdapter
{
    public OpenAiCompatibleAdapter(AiProviderDefinition definition) : base(definition)
    {
    }

    public override async Task<IReadOnlyList<AiModel>> DiscoverModelsAsync(CancellationToken cancellationToken = default)
    {
        if (!Definition.DiscoverModels)
            return [];

        var payload = await GetJsonAsync<ModelListResponse>(ApiEndpoint("models"), cancellationToken);

        return payload.Data
            .Where(model => !string.IsNullOrWhiteSpace(model.Id))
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
        CancellationToken cancellationToken = default)
    {
        var request = new
        {
            model = SplitModel(model, Definition.Id).ModelId,
            messages = messages.Select(SerializeMessage).ToArray(),
            tools = tools.Count == 0 ? null : tools,
            tool_choice = tools.Count == 0 ? null : "auto",
            stream = false,
            temperature = 0.1
        };

        var payload = await PostJsonAsync<object, OpenAiCompletionResponse>(
            ApiEndpoint("chat/completions"), request, cancellationToken);
        var message = payload.Choices.FirstOrDefault()?.Message ?? new OpenAiMessageDto();
        var calls = ParseToolCalls(message);
        var content = message.Content ?? string.Empty;
        var assistant = new AiMessage("assistant", content, calls);
        return new AiCompletionResult(CleanOutput(content), calls, assistant);
    }

    private static object SerializeMessage(AiMessage message)
    {
        if (message.Role == "tool")
            return new { role = message.Role, tool_call_id = message.ToolCallId, content = message.Content };

        if (message.ToolCalls is { Count: > 0 })
        {
            var calls = message.ToolCalls.Select(call => new
            {
                id = call.Id,
                type = "function",
                function = new { name = call.Name, arguments = call.Arguments.GetRawText() }
            });
            return new { role = message.Role, content = message.Content, tool_calls = calls };
        }

        return new { role = message.Role, content = message.Content };
    }

    private static IReadOnlyList<AiToolCall> ParseToolCalls(OpenAiMessageDto message)
    {
        return message.ToolCalls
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
