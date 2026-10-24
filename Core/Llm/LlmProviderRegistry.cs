using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Revbro.Core.Llm;

/// <summary>
/// Builds the provider catalog from built-in environment conventions and optional
/// user-defined JSON. Adding a provider therefore does not require a code change.
/// </summary>
public static class LlmProviderRegistry
{
    /// <summary>Parses one provider object or an array of provider objects.</summary>
    public static IReadOnlyList<LlmProviderDefinition> FromJson(string json)
    {
        var providers = new List<LlmProviderDefinition>();
        LoadJson(providers, new HashSet<string>(StringComparer.OrdinalIgnoreCase), json);
        return providers;
    }

    public static IReadOnlyList<LlmProviderDefinition> FromEnvironment()
    {
        var providers = new List<LlmProviderDefinition>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Add(providers, ids, new LlmProviderDefinition
        {
            Id = "opencode",
            Name = "OpenCode",
            BaseUrl = Environment.GetEnvironmentVariable("OPENCODE_BASE_URL")
                      ?? "http://127.0.0.1:4096/",
            ApiKey = Environment.GetEnvironmentVariable("OPENCODE_API_KEY"),
            DefaultModel = Environment.GetEnvironmentVariable("OPENCODE_MODEL"),
            Protocol = LlmProviderProtocol.OpenCode,
            FreeModelsOnly = true
        });

        AddWhenConfigured(providers, ids, "openai", "OpenAI", "OPENAI_API_KEY",
            "https://api.openai.com/v1", LlmProviderProtocol.OpenAiCompatible);
        AddWhenConfigured(providers, ids, "anthropic", "Anthropic", "ANTHROPIC_API_KEY",
            "https://api.anthropic.com/v1", LlmProviderProtocol.Anthropic);
        AddWhenConfigured(providers, ids, "deepseek", "DeepSeek", "DEEPSEEK_API_KEY",
            "https://api.deepseek.com/v1", LlmProviderProtocol.OpenAiCompatible);
        AddWhenConfigured(providers, ids, "google", "Google", "GEMINI_API_KEY",
            "https://generativelanguage.googleapis.com/v1beta/openai", LlmProviderProtocol.OpenAiCompatible);
        AddWhenConfigured(providers, ids, "mistral", "Mistral", "MISTRAL_API_KEY",
            "https://api.mistral.ai/v1", LlmProviderProtocol.OpenAiCompatible);

        var genericBaseUrl = GetEnvironmentVariable("REVBRO_LLM_BASE_URL");
        if (!string.IsNullOrWhiteSpace(genericBaseUrl))
        {
            Add(providers, ids, new LlmProviderDefinition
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

        return providers;
    }

    private static void AddWhenConfigured(
        ICollection<LlmProviderDefinition> providers,
        ISet<string> ids,
        string id,
        string name,
        string apiKeyVariable,
        string defaultBaseUrl,
        LlmProviderProtocol protocol)
    {
        var apiKey = Environment.GetEnvironmentVariable(apiKeyVariable);
        var baseUrl = Environment.GetEnvironmentVariable($"{id.ToUpperInvariant()}_BASE_URL")
                      ?? defaultBaseUrl;
        if (!string.IsNullOrWhiteSpace(apiKey) || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable($"{id.ToUpperInvariant()}_BASE_URL")))
        {
            Add(providers, ids, new LlmProviderDefinition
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

    private static void LoadJson(ICollection<LlmProviderDefinition> providers, ISet<string> ids, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            IEnumerable<JsonElement> items = document.RootElement.ValueKind == JsonValueKind.Array
                ? document.RootElement.EnumerateArray()
                : new[] { document.RootElement };

            foreach (var item in items)
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("id", out var idElement) ||
                    !item.TryGetProperty("baseUrl", out var baseUrlElement))
                    continue;

                var id = idElement.GetString();
                var baseUrl = baseUrlElement.GetString();
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(baseUrl)) continue;

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (item.TryGetProperty("headers", out var headersElement) && headersElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var header in headersElement.EnumerateObject())
                        if (header.Value.ValueKind == JsonValueKind.String)
                            headers[header.Name] = header.Value.GetString()!;
                }

                var apiKey = item.TryGetProperty("apiKey", out var keyElement)
                    ? keyElement.GetString()
                    : null;
                if (item.TryGetProperty("apiKeyEnv", out var keyEnvElement))
                    apiKey = Environment.GetEnvironmentVariable(keyEnvElement.GetString() ?? string.Empty) ?? apiKey;

                Add(providers, ids, new LlmProviderDefinition
                {
                    Id = id,
                    Name = item.TryGetProperty("name", out var name) ? name.GetString() ?? id : id,
                    BaseUrl = baseUrl,
                    Protocol = ParseProtocol(item.TryGetProperty("protocol", out var protocol) ? protocol.GetString() : null),
                    ApiKey = apiKey,
                    DefaultModel = item.TryGetProperty("defaultModel", out var model) ? model.GetString() : null,
                    DiscoverModels = !item.TryGetProperty("discoverModels", out var discover) || discover.GetBoolean(),
                    FreeModelsOnly = item.TryGetProperty("freeModelsOnly", out var free) && free.GetBoolean(),
                    Headers = headers
                });
            }
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"Unable to parse REVBRO_LLM_PROVIDERS: {ex.Message}");
        }
    }

    private static void Add(ICollection<LlmProviderDefinition> providers, ISet<string> ids, LlmProviderDefinition provider)
    {
        if (string.IsNullOrWhiteSpace(provider.Id) || string.IsNullOrWhiteSpace(provider.BaseUrl) || !ids.Add(provider.Id))
            return;
        providers.Add(provider);
    }

    private static LlmProviderProtocol ParseProtocol(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "anthropic" or "claude" => LlmProviderProtocol.Anthropic,
        "opencode" => LlmProviderProtocol.OpenCode,
        _ => LlmProviderProtocol.OpenAiCompatible
    };

    private static string? GetEnvironmentVariable(string name) =>
        Environment.GetEnvironmentVariable(name) ??
        Environment.GetEnvironmentVariable(name.Replace("REVBRO", "REVbro", StringComparison.Ordinal));
}
