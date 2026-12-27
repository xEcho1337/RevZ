using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RevZ.Core.AI.Providers;

internal sealed class ModelListResponse
{
    [JsonPropertyName("data")]
    public List<ModelDto> Data { get; init; } = [];
}

internal sealed class ModelDto
{
    public string Id { get; init; } = string.Empty;
    public string? Name { get; init; }

    [JsonPropertyName("display_name")]
    public string? DisplayName { get; init; }

    [JsonPropertyName("providerID")]
    public string? ProviderId { get; init; }

    [JsonPropertyName("owned_by")]
    public string? OwnedBy { get; init; }

    public string? Status { get; init; }
    public bool? Enabled { get; init; }
    public bool? Archived { get; init; }
    public ModelCapabilitiesDto? Capabilities { get; init; }
    public List<ModelCostDto>? Cost { get; init; }
}

internal sealed class ModelCapabilitiesDto
{
    [JsonPropertyName("completion_chat")]
    public bool? CompletionChat { get; init; }

    [JsonPropertyName("function_calling")]
    public bool? FunctionCalling { get; init; }
}

internal sealed class ModelCostDto
{
    public double? Input { get; init; }
}

internal sealed class OpenAiCompletionResponse
{
    public List<OpenAiChoiceDto> Choices { get; init; } = [];
}

internal sealed class OpenAiResponsesResponse
{
    public List<OpenAiResponseOutputItem> Output { get; init; } = [];
}

internal sealed class OpenAiResponseOutputItem
{
    public string? Type { get; init; }
    public string? Id { get; init; }

    [JsonPropertyName("call_id")]
    public string? CallId { get; init; }

    public string? Name { get; init; }
    public string? Arguments { get; init; }
    public List<OpenAiResponseContentItem>? Content { get; init; }
    public List<OpenAiResponseSummaryItem>? Summary { get; init; }
}

internal sealed class OpenAiResponseContentItem
{
    public string? Type { get; init; }
    public string? Text { get; init; }
}

internal sealed class OpenAiResponseSummaryItem
{
    public string? Text { get; init; }
}

internal sealed class OpenAiChoiceDto
{
    public OpenAiMessageDto Message { get; init; } = new();
}

internal sealed class OpenAiMessageDto
{
    public JsonElement Content { get; init; }

    [JsonPropertyName("reasoning_content")]
    public string? ReasoningContent { get; init; }

    [JsonPropertyName("tool_calls")]
    public List<OpenAiToolCallDto>? ToolCalls { get; init; }
}

internal sealed class OpenAiToolCallDto
{
    public string Id { get; init; } = string.Empty;
    public OpenAiFunctionDto Function { get; init; } = new();
}

internal sealed class OpenAiFunctionDto
{
    public string Name { get; init; } = string.Empty;
    public JsonElement Arguments { get; init; }
}

internal sealed class AnthropicCompletionResponse
{
    public List<AnthropicContentBlockDto> Content { get; init; } = [];
}

internal sealed class AnthropicContentBlockDto
{
    public string Type { get; init; } = string.Empty;
    public string? Text { get; init; }
    public string? Id { get; init; }
    public string? Name { get; init; }
    public JsonElement Input { get; init; }
}
