using System;
using System.Collections.Generic;

namespace Revbro.Core.Llm;

/// <summary>Wire protocol implemented by an LLM provider.</summary>
public enum LlmProviderProtocol
{
    OpenAiCompatible,
    Anthropic,
    OpenCode
}

/// <summary>Configuration for one independently addressable LLM provider.</summary>
public sealed record LlmProviderDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string BaseUrl { get; init; }
    public LlmProviderProtocol Protocol { get; init; } = LlmProviderProtocol.OpenAiCompatible;
    public string? ApiKey { get; init; }
    public string? DefaultModel { get; init; }
    public bool DiscoverModels { get; init; } = true;
    public bool FreeModelsOnly { get; init; }
    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Model exposed by a provider and suitable for selecting in the chat UI.</summary>
public sealed record LlmModel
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

public sealed record LlmMessage(string Role, string Content);
