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

    public string? Status { get; init; }
    public bool? Enabled { get; init; }
    public List<ModelCostDto>? Cost { get; init; }
}

internal sealed class ModelCostDto
{
    public double? Input { get; init; }
}

internal sealed class OpenAiCompletionResponse
{
    public List<OpenAiChoiceDto> Choices { get; init; } = [];
}

internal sealed class OpenAiChoiceDto
{
    public OpenAiMessageDto Message { get; init; } = new();
}

internal sealed class OpenAiMessageDto
{
    public string? Content { get; init; }

    [JsonPropertyName("tool_calls")]
    public List<OpenAiToolCallDto> ToolCalls { get; init; } = [];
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

internal sealed class OpenCodeSessionResponse
{
    public OpenCodeSessionDto Data { get; init; } = new();
}

internal sealed class OpenCodeSessionDto
{
    public string Id { get; init; } = string.Empty;
}

internal sealed class OpenCodeMessageResponse
{
    public List<OpenCodeEventDto> Data { get; init; } = [];
}

internal sealed class OpenCodeFormListResponse
{
    public List<OpenCodeFormDto> Data { get; init; } = [];
}

internal sealed class OpenCodeFormDto
{
    public string Id { get; init; } = string.Empty;
    public string SessionID { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public List<OpenCodeFormFieldDto> Fields { get; init; } = [];
}

internal sealed class OpenCodeFormFieldDto
{
    public string Key { get; init; } = string.Empty;
    public string Type { get; init; } = "string";
    public string? Title { get; init; }
    public string? Description { get; init; }
    public bool Required { get; init; }
    public bool Hidden { get; init; }
    public bool Custom { get; init; }
    public string? Placeholder { get; init; }
    public JsonElement Default { get; init; }
    public List<OpenCodeFormOptionDto> Options { get; init; } = [];
    public int? MinItems { get; init; }
    public int? MaxItems { get; init; }
}

internal sealed class OpenCodeFormOptionDto
{
    public string Value { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string? Description { get; init; }
}

internal sealed class OpenCodePromptResponse
{
    public OpenCodePromptDto Data { get; init; } = new();
}

internal sealed class OpenCodePromptDto
{
    public OpenCodeTimeDto Time { get; init; } = new();
}

internal sealed class OpenCodeTimeDto
{
    public long Created { get; init; }
}

internal sealed class OpenCodeEventDto
{
    public string? Type { get; init; }
    public string? Id { get; init; }
    public string? Outcome { get; init; }
    public string? Finish { get; init; }
    public OpenCodeErrorDto? Error { get; init; }
    public string? Message { get; init; }
    public string? Reason { get; init; }
    public string? Cause { get; init; }
    public OpenCodeTimeDto Time { get; init; } = new();
    public List<OpenCodePartDto> Content { get; init; } = [];
}

internal sealed class OpenCodeErrorDto
{
    public string? Type { get; init; }
    public string? Message { get; init; }
    public int? Status { get; init; }
    public JsonElement Response { get; init; }
}

internal sealed class OpenCodePartDto
{
    public string? Type { get; init; }
    public string? Id { get; init; }
    public string? Tool { get; init; }
    public string? Name { get; init; }
    public string? Text { get; init; }
    public JsonElement Input { get; init; }
    public OpenCodeToolStateDto? State { get; init; }
}

internal sealed class OpenCodeToolStateDto
{
    public string? Status { get; init; }
    public JsonElement Input { get; init; }
    public List<OpenCodeTextDto> Content { get; init; } = [];
}

internal sealed class OpenCodeTextDto
{
    public string? Type { get; init; }
    public string? Text { get; init; }
}
