using System;
using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.AI;

/// <summary>Reasoning controls documented by each provider; unknown models use their defaults.</summary>
public static class ReasoningEfforts
{
    public const string Default = "default";

    public static IReadOnlyList<string> ForModel(AiProviderDefinition provider, string model, string? ownedBy = null)
    {
        var id = model.ToLowerInvariant();
        var providerId = provider.Id.ToLowerInvariant();
        string? family = null;
        foreach (var registered in AiProviderRegistry.BuiltInDefinitions())
        {
            if (!string.Equals(registered.Id, providerId, StringComparison.OrdinalIgnoreCase))
                continue;

            family = registered.Id.ToLowerInvariant();
            break;
        }

        family ??= ownedBy?.Trim().ToLowerInvariant();
        var levels = family switch
        {
            "openai" => OpenAi(id),
            // https://api-docs.deepseek.com/guides/thinking_mode/
            "deepseek" => ["none", "low", "high", "max"],
            "google" or "gemini" => Google(id),
            "anthropic" => Anthropic(id),
            "mistral" => Mistral(id),
            "subq" => ["low", "high", "max"],
            _ => []
        };

        return levels.Length == 0 ? [] : Array.AsReadOnly(new[] { Default }.Concat(levels).ToArray());
    }

    // https://developers.openai.com/api/docs/guides/reasoning
    private static string[] OpenAi(string id)
    {
        if (id.Contains("chat-latest", StringComparison.Ordinal) || id.Contains("deep-research", StringComparison.Ordinal))
            return [];
        if (IsFamily(id, "gpt-6") || IsFamily(id, "gpt-6.1"))
            return ["low", "medium", "high", "xhigh", "max"];
        if (IsFamily(id, "gpt-5.6"))
            return ["low", "medium", "high", "xhigh", "max"];
        if (id.Contains("-pro", StringComparison.Ordinal))
            return [];
        if (IsFamily(id, "gpt-5.2-codex"))
            return ["low", "medium", "high", "xhigh"];
        if (IsFamily(id, "gpt-5.2") || IsFamily(id, "gpt-5.4"))
            return ["none", "low", "medium", "high", "xhigh"];
        if (IsFamily(id, "gpt-5.3-codex") || IsFamily(id, "gpt-5.5") || IsFamily(id, "gpt-5.1-codex-max"))
            return ["low", "medium", "high", "xhigh"];
        if (IsFamily(id, "gpt-5.1-codex") || IsFamily(id, "gpt-5-codex"))
            return ["low", "medium", "high"];
        if (IsFamily(id, "gpt-5.1"))
            return ["none", "low", "medium", "high"];
        if (IsFamily(id, "gpt-5") || IsFamily(id, "gpt-5-mini") || IsFamily(id, "gpt-5-nano"))
            return ["minimal", "low", "medium", "high"];
        if (IsFamily(id, "o1") && !IsFamily(id, "o1-mini") && !IsFamily(id, "o1-preview")
            || IsFamily(id, "o3") || IsFamily(id, "o4-mini"))
            return ["low", "medium", "high"];
        return [];
    }

    // https://ai.google.dev/gemini-api/docs/openai#thinking
    private static string[] Google(string id)
    {
        if (IsFamily(id, "gemini-4-hydrogen"))
            return ["low", "medium", "high", "xhigh"];
        if (IsFamily(id, "gemini-4") || IsFamily(id, "gemini-3.1-pro"))
            return ["low", "medium", "high"];
        if (IsFamily(id, "gemini-3-pro"))
            return ["low", "high"];
        if (IsFamily(id, "gemini-3-flash") || IsFamily(id, "gemini-3.1-flash-lite"))
            return ["minimal", "low", "medium", "high"];
        if (IsFamily(id, "gemini-2.5-flash"))
            return ["none", "low", "medium", "high"];
        if (IsFamily(id, "gemini-2.5-pro"))
            return ["low", "medium", "high"];
        return [];
    }

    // https://platform.claude.com/docs/en/build-with-claude/effort
    private static string[] Anthropic(string id)
    {
        if (new[] { "claude-fable-5", "claude-mythos-5", "claude-opus-5", "claude-opus-4-8", "claude-opus-4-7",
                "claude-sonnet-5", "claude-haiku-5-5" }.Any(family => IsFamily(id, family)))
            return ["low", "medium", "high", "xhigh", "max"];
        if (IsFamily(id, "claude-opus-4-6") || IsFamily(id, "claude-sonnet-4-6"))
            return ["low", "medium", "high", "max"];
        if (IsFamily(id, "claude-opus-4-5"))
            return ["low", "medium", "high"];
        return [];
    }

    // https://docs.mistral.ai/inference/conversations/reasoning
    private static string[] Mistral(string id)
    {
        if (IsFamily(id, "mistral-large-4"))
            return ["low", "medium", "high"];
        if (IsFamily(id, "mistral-small-2603") || IsFamily(id, "mistral-medium-3-5"))
            return ["none", "high"];
        if (IsFamily(id, "zai-glm-5-3"))
            return ["low", "high", "max"];
        return [];
    }

    private static bool IsFamily(string id, string family) =>
        id == family || id.StartsWith(family + "-", StringComparison.Ordinal);
}
