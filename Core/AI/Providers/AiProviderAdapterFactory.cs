using System;

namespace Revbro.Core.AI.Providers;

public static class AiProviderAdapterFactory
{
    public static IAiProviderAdapter Create(AiProviderDefinition definition) => definition.Protocol switch
    {
        AiProviderProtocol.Anthropic => new AnthropicAdapter(definition),
        AiProviderProtocol.OpenCode => new OpenCodeAdapter(definition),
        AiProviderProtocol.OpenAiCompatible => new OpenAiCompatibleAdapter(definition),
        _ => throw new ArgumentOutOfRangeException(nameof(definition.Protocol), definition.Protocol, "Unsupported AI provider protocol.")
    };
}
