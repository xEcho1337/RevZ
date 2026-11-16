using System;
using System.Collections.Generic;
using System.Text.Json;
using RevZ.Core.AI.MCP;

namespace RevZ.Core.AI;

/// <summary>Wire protocol implemented by an LLM provider.</summary>
public enum AiProviderProtocol
{
    OpenAiCompatible,
    Anthropic
}

/// <summary>Configuration for one independently addressable LLM provider.</summary>
public sealed record AiProviderDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string BaseUrl { get; init; }
    public AiProviderProtocol Protocol { get; init; } = AiProviderProtocol.OpenAiCompatible;
    public string? ApiKey { get; init; }
    public string? DefaultModel { get; init; }
    public bool DiscoverModels { get; init; } = true;
    public bool FreeModelsOnly { get; init; }
    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Model exposed by a provider and suitable for selecting in the chat UI.</summary>
public sealed record AiModel
{
    public required string Id { get; init; }
    public required string ProviderId { get; init; }
    public required string ProviderName { get; init; }
    public string? DisplayName { get; init; }
    public bool IsFree { get; init; }

    public string Name => string.IsNullOrWhiteSpace(DisplayName) ? Id : DisplayName;
    public string Value => $"{ProviderId}/{Id}";

    public override string ToString() => Value;
}

public sealed record AiMessage(
    string Role,
    string Content,
    IReadOnlyList<AiToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    string? ReasoningContent = null,
    JsonElement? ProviderContent = null);
