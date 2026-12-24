using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RevZ.Config;

namespace RevZ.Core.AI;

/// <summary>
/// Builds the provider catalog from built-in environment conventions and optional
/// user-defined JSON. Adding a provider therefore does not require a code change.
/// </summary>
public static class AiProviderRegistry
{
    /// <summary>Parses one provider object or an array of provider objects.</summary>
    public static IReadOnlyList<AiProviderDefinition> FromJson(string json)
    {
        var providers = new List<AiProviderDefinition>();
        LoadJson(providers, new HashSet<string>(StringComparer.OrdinalIgnoreCase), json);
        return providers;
    }

    /// <summary>Returns the providers shown by default in the Settings window.</summary>
    public static IReadOnlyList<AiProviderDefinition> BuiltInDefinitions() =>
    [
        new()
        {
            Id = "anthropic",
            Name = "Claude (Anthropic)",
            BaseUrl = GetEnvironmentVariable("ANTHROPIC_BASE_URL") ?? "https://api.anthropic.com/v1",
            ApiKey = GetEnvironmentVariable("ANTHROPIC_API_KEY"),
            DefaultModel = GetEnvironmentVariable("ANTHROPIC_MODEL"),
            Protocol = AiProviderProtocol.Anthropic
        },
        new()
        {
            Id = "openai",
            Name = "Codex (OpenAI)",
            BaseUrl = GetEnvironmentVariable("OPENAI_BASE_URL") ?? "https://api.openai.com/v1",
            ApiKey = GetEnvironmentVariable("OPENAI_API_KEY"),
            DefaultModel = GetEnvironmentVariable("OPENAI_MODEL"),
            Protocol = AiProviderProtocol.OpenAiCompatible
        },
        new()
        {
            Id = "deepseek",
            Name = "DeepSeek",
            BaseUrl = GetEnvironmentVariable("DEEPSEEK_BASE_URL") ?? "https://api.deepseek.com/v1",
            ApiKey = GetEnvironmentVariable("DEEPSEEK_API_KEY"),
            DefaultModel = GetEnvironmentVariable("DEEPSEEK_MODEL"),
            Protocol = AiProviderProtocol.OpenAiCompatible
        },
        new()
        {
            Id = "google",
            Name = "Google Gemini",
            BaseUrl = GetEnvironmentVariable("GOOGLE_BASE_URL") ?? "https://generativelanguage.googleapis.com/v1beta/openai",
            ApiKey = GetEnvironmentVariable("GEMINI_API_KEY") ?? GetEnvironmentVariable("GOOGLE_API_KEY"),
            DefaultModel = GetEnvironmentVariable("GOOGLE_MODEL") ?? GetEnvironmentVariable("GEMINI_MODEL"),
            Protocol = AiProviderProtocol.OpenAiCompatible
        },
        new()
        {
            Id = "mistral",
            Name = "Mistral",
            BaseUrl = GetEnvironmentVariable("MISTRAL_BASE_URL") ?? "https://api.mistral.ai/v1",
            ApiKey = GetEnvironmentVariable("MISTRAL_API_KEY"),
            DefaultModel = GetEnvironmentVariable("MISTRAL_MODEL"),
            Protocol = AiProviderProtocol.OpenAiCompatible
        },
        new()
        {
            Id = "subq",
            Name = "SubQ",
            BaseUrl = GetEnvironmentVariable("SUBQ_BASE_URL") ?? "https://api.subq.ai/v1",
            ApiKey = GetEnvironmentVariable("SUBQ_API_KEY"),
            DefaultModel = GetEnvironmentVariable("SUBQ_MODEL"),
            Protocol = AiProviderProtocol.OpenAiCompatible
        }
    ];

    public static IReadOnlyList<AiProviderDefinition> FromEnvironment()
    {
        var providers = new List<AiProviderDefinition>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AddWhenConfigured(providers, ids, "openai", "OpenAI", "OPENAI_API_KEY",
            "https://api.openai.com/v1", AiProviderProtocol.OpenAiCompatible);
        AddWhenConfigured(providers, ids, "anthropic", "Anthropic", "ANTHROPIC_API_KEY",
            "https://api.anthropic.com/v1", AiProviderProtocol.Anthropic);
        AddWhenConfigured(providers, ids, "deepseek", "DeepSeek", "DEEPSEEK_API_KEY",
            "https://api.deepseek.com/v1", AiProviderProtocol.OpenAiCompatible);
        AddWhenConfigured(providers, ids, "google", "Google", "GEMINI_API_KEY",
            "https://generativelanguage.googleapis.com/v1beta/openai", AiProviderProtocol.OpenAiCompatible);
        AddWhenConfigured(providers, ids, "mistral", "Mistral", "MISTRAL_API_KEY",
            "https://api.mistral.ai/v1", AiProviderProtocol.OpenAiCompatible);
        AddWhenConfigured(providers, ids, "subq", "SubQ", "SUBQ_API_KEY",
            "https://api.subq.ai/v1", AiProviderProtocol.OpenAiCompatible);

        var genericBaseUrl = GetEnvironmentVariable("REVBRO_LLM_BASE_URL");
        if (!string.IsNullOrWhiteSpace(genericBaseUrl)
            && !IsRemovedProvider(GetEnvironmentVariable("REVBRO_LLM_PROTOCOL")))
        {
            Add(providers, ids, new AiProviderDefinition
            {
                Id = GetEnvironmentVariable("REVBRO_LLM_PROVIDER_ID") ?? "custom",
                Name = GetEnvironmentVariable("REVBRO_LLM_PROVIDER_NAME") ?? "Custom provider",
                BaseUrl = genericBaseUrl,
                ApiKey = GetEnvironmentVariable("REVBRO_LLM_API_KEY"),
                DefaultModel = GetEnvironmentVariable("REVBRO_LLM_MODEL"),
                Protocol = ParseProtocol(GetEnvironmentVariable("REVBRO_LLM_PROTOCOL"))
            });
        }

        var jsonPath = GetEnvironmentVariable("REVBRO_LLM_PROVIDERS_FILE");
        if (!string.IsNullOrWhiteSpace(jsonPath) && File.Exists(jsonPath))
            LoadJson(providers, ids, File.ReadAllText(jsonPath));

        var json = GetEnvironmentVariable("REVBRO_LLM_PROVIDERS");
        if (!string.IsNullOrWhiteSpace(json))
            LoadJson(providers, ids, json);

        // A disabled entry in Settings explicitly wins over environment-based
        // discovery.
        foreach (var disabled in ConfigManager.CurrentConfig.AiProviders?.Where(provider => !provider.Enabled) ?? [])
        {
            providers.RemoveAll(provider =>
                string.Equals(provider.Id, disabled.Id, StringComparison.OrdinalIgnoreCase));
        }

        // Settings edited in RevZ are merged after environment providers. This
        // keeps existing environment-based setups working while allowing users
        // to add providers from the UI without editing a file.
        foreach (var configured in ConfigManager.CurrentConfig.AiProviders ?? [])
        {
            if (!configured.Enabled
                || IsRemovedProvider(configured.Id)
                || !Enum.IsDefined(configured.Protocol)
                || string.IsNullOrWhiteSpace(configured.Id)
                || string.IsNullOrWhiteSpace(configured.BaseUrl))
                continue;

            var provider = new AiProviderDefinition
            {
                Id = configured.Id.Trim(),
                Name = string.IsNullOrWhiteSpace(configured.Name) ? configured.Id.Trim() : configured.Name.Trim(),
                BaseUrl = configured.BaseUrl.Trim(),
                Protocol = configured.Protocol,
                ApiKey = configured.ApiKey
            };

            // Explicit settings take precedence over an environment provider with
            // the same id, so a UI-configured OpenAI/DeepSeek entry is effective.
            var existingIndex = providers.FindIndex(existing =>
                string.Equals(existing.Id, provider.Id, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
                providers[existingIndex] = provider;
            else
                Add(providers, ids, provider);
        }

        return providers;
    }

    private static void AddWhenConfigured(
        ICollection<AiProviderDefinition> providers,
        ISet<string> ids,
        string id,
        string name,
        string apiKeyVariable,
        string defaultBaseUrl,
        AiProviderProtocol protocol)
    {
        var apiKey = Environment.GetEnvironmentVariable(apiKeyVariable);
        var baseUrl = Environment.GetEnvironmentVariable($"{id.ToUpperInvariant()}_BASE_URL")
                      ?? defaultBaseUrl;
        if (!string.IsNullOrWhiteSpace(apiKey) || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable($"{id.ToUpperInvariant()}_BASE_URL")))
        {
            Add(providers, ids, new AiProviderDefinition
            {
                Id = id,
                Name = name,
                BaseUrl = baseUrl,
                ApiKey = apiKey,
                DefaultModel = Environment.GetEnvironmentVariable($"{id.ToUpperInvariant()}_MODEL"),
                Protocol = protocol
            });
        }
    }

    private static void LoadJson(ICollection<AiProviderDefinition> providers, ISet<string> ids, string json)
    {
        try
        {
            List<AiProviderFileDefinition> items = json.TrimStart().StartsWith('[')
                ? JsonSerializer.Deserialize<List<AiProviderFileDefinition>>(json) ?? []
                : [JsonSerializer.Deserialize<AiProviderFileDefinition>(json) ?? new AiProviderFileDefinition()];

            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.BaseUrl)
                    || IsRemovedProvider(item.Id) || IsRemovedProvider(item.Protocol))
                    continue;

                var apiKey = item.ApiKey;
                if (!string.IsNullOrWhiteSpace(item.ApiKeyEnv))
                    apiKey = Environment.GetEnvironmentVariable(item.ApiKeyEnv) ?? apiKey;

                Add(providers, ids, new AiProviderDefinition
                {
                    Id = item.Id,
                    Name = string.IsNullOrWhiteSpace(item.Name) ? item.Id : item.Name,
                    BaseUrl = item.BaseUrl,
                    Protocol = ParseProtocol(item.Protocol),
                    ApiKey = apiKey,
                    DefaultModel = item.DefaultModel,
                    DiscoverModels = item.DiscoverModels,
                    FreeModelsOnly = item.FreeModelsOnly,
                    Headers = item.Headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                });
            }
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"Unable to parse REVBRO_LLM_PROVIDERS: {ex.Message}");
        }
    }

    private sealed class AiProviderFileDefinition
    {
        public string? Id { get; init; }
        public string? Name { get; init; }
        public string? BaseUrl { get; init; }
        public string? Protocol { get; init; }
        public string? ApiKey { get; init; }
        public string? ApiKeyEnv { get; init; }
        public string? DefaultModel { get; init; }
        public bool DiscoverModels { get; init; } = true;
        public bool FreeModelsOnly { get; init; }
        public Dictionary<string, string>? Headers { get; init; }
    }

    private static void Add(ICollection<AiProviderDefinition> providers, ISet<string> ids, AiProviderDefinition provider)
    {
        if (string.IsNullOrWhiteSpace(provider.Id) || string.IsNullOrWhiteSpace(provider.BaseUrl)
            || IsRemovedProvider(provider.Id) || !Enum.IsDefined(provider.Protocol) || !ids.Add(provider.Id))
            return;
        providers.Add(provider);
    }

    private static AiProviderProtocol ParseProtocol(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "anthropic" or "claude" => AiProviderProtocol.Anthropic,
        _ => AiProviderProtocol.OpenAiCompatible
    };

    private static string? GetEnvironmentVariable(string name) =>
        Environment.GetEnvironmentVariable(name) ??
        Environment.GetEnvironmentVariable(name.Replace("REVBRO", "REVbro", StringComparison.Ordinal));

    // Ignore obsolete saved entries rather than treating them as custom providers.
    internal static bool IsRemovedProvider(string? id) =>
        string.Equals(id?.Trim(), "opencode", StringComparison.OrdinalIgnoreCase);
}
