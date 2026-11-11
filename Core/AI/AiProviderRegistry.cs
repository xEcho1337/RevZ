using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        new AiProviderDefinition
        {
            Id = "opencode",
            Name = "OpenCode",
            BaseUrl = ResolveOpenCodeBaseUrl(),
            ApiKey = OpenCodeCredentials.Resolve(),
            DefaultModel = Environment.GetEnvironmentVariable("OPENCODE_MODEL"),
            Protocol = AiProviderProtocol.OpenCode,
            FreeModelsOnly = true
        },
        new AiProviderDefinition
        {
            Id = "anthropic",
            Name = "Claude (Anthropic)",
            BaseUrl = GetEnvironmentVariable("ANTHROPIC_BASE_URL") ?? "https://api.anthropic.com/v1",
            ApiKey = GetEnvironmentVariable("ANTHROPIC_API_KEY"),
            DefaultModel = GetEnvironmentVariable("ANTHROPIC_MODEL"),
            Protocol = AiProviderProtocol.Anthropic
        },
        new AiProviderDefinition
        {
            Id = "openai",
            Name = "Codex (OpenAI)",
            BaseUrl = GetEnvironmentVariable("OPENAI_BASE_URL") ?? "https://api.openai.com/v1",
            ApiKey = GetEnvironmentVariable("OPENAI_API_KEY"),
            DefaultModel = GetEnvironmentVariable("OPENAI_MODEL"),
            Protocol = AiProviderProtocol.OpenAiCompatible
        },
        new AiProviderDefinition
        {
            Id = "deepseek",
            Name = "DeepSeek",
            BaseUrl = GetEnvironmentVariable("DEEPSEEK_BASE_URL") ?? "https://api.deepseek.com/v1",
            ApiKey = GetEnvironmentVariable("DEEPSEEK_API_KEY"),
            DefaultModel = GetEnvironmentVariable("DEEPSEEK_MODEL"),
            Protocol = AiProviderProtocol.OpenAiCompatible
        },
        new AiProviderDefinition
        {
            Id = "google",
            Name = "Google Gemini",
            BaseUrl = GetEnvironmentVariable("GOOGLE_BASE_URL") ?? "https://generativelanguage.googleapis.com/v1beta/openai",
            ApiKey = GetEnvironmentVariable("GEMINI_API_KEY") ?? GetEnvironmentVariable("GOOGLE_API_KEY"),
            DefaultModel = GetEnvironmentVariable("GOOGLE_MODEL") ?? GetEnvironmentVariable("GEMINI_MODEL"),
            Protocol = AiProviderProtocol.OpenAiCompatible
        },
        new AiProviderDefinition
        {
            Id = "mistral",
            Name = "Mistral",
            BaseUrl = GetEnvironmentVariable("MISTRAL_BASE_URL") ?? "https://api.mistral.ai/v1",
            ApiKey = GetEnvironmentVariable("MISTRAL_API_KEY"),
            DefaultModel = GetEnvironmentVariable("MISTRAL_MODEL"),
            Protocol = AiProviderProtocol.OpenAiCompatible
        }
    ];

    public static IReadOnlyList<AiProviderDefinition> FromEnvironment()
    {
        var providers = new List<AiProviderDefinition>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Add(providers, ids, new AiProviderDefinition
        {
            Id = "opencode",
            Name = "OpenCode",
            BaseUrl = ResolveOpenCodeBaseUrl(),
            ApiKey = OpenCodeCredentials.Resolve(),
            DefaultModel = Environment.GetEnvironmentVariable("OPENCODE_MODEL"),
            Protocol = AiProviderProtocol.OpenCode,
            FreeModelsOnly = true
        });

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

        var genericBaseUrl = GetEnvironmentVariable("REVBRO_LLM_BASE_URL");
        if (!string.IsNullOrWhiteSpace(genericBaseUrl))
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
        // discovery, including the always-present OpenCode provider.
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
                || string.IsNullOrWhiteSpace(configured.Id)
                || string.IsNullOrWhiteSpace(configured.BaseUrl))
                continue;

            var provider = new AiProviderDefinition
            {
                Id = configured.Id.Trim(),
                Name = string.IsNullOrWhiteSpace(configured.Name) ? configured.Id.Trim() : configured.Name.Trim(),
                BaseUrl = configured.BaseUrl.Trim(),
                Protocol = configured.Protocol,
                ApiKey = configured.ApiKey,
                FreeModelsOnly = string.Equals(configured.Id, "opencode", StringComparison.OrdinalIgnoreCase)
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
            var items = json.TrimStart().StartsWith("[", StringComparison.Ordinal)
                ? JsonSerializer.Deserialize<List<AiProviderFileDefinition>>(json) ?? []
                : new List<AiProviderFileDefinition>
                {
                    JsonSerializer.Deserialize<AiProviderFileDefinition>(json) ?? new AiProviderFileDefinition()
                };

            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.BaseUrl))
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
        if (string.IsNullOrWhiteSpace(provider.Id) || string.IsNullOrWhiteSpace(provider.BaseUrl) || !ids.Add(provider.Id))
            return;
        providers.Add(provider);
    }

    private static AiProviderProtocol ParseProtocol(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "anthropic" or "claude" => AiProviderProtocol.Anthropic,
        "opencode" => AiProviderProtocol.OpenCode,
        _ => AiProviderProtocol.OpenAiCompatible
    };

    private static string? GetEnvironmentVariable(string name) =>
        Environment.GetEnvironmentVariable(name) ??
        Environment.GetEnvironmentVariable(name.Replace("REVBRO", "REVbro", StringComparison.Ordinal));

    private static string ResolveOpenCodeBaseUrl()
    {
        var server = Environment.GetEnvironmentVariable("OPENCODE_SERVER_URL");
        if (Uri.TryCreate(server, UriKind.Absolute, out _))
            return server!;

        try
        {
            var executable = "opencode";
            var bundled = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".opencode", "bin", "opencode");
            if (File.Exists(bundled)) executable = bundled;
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "service status",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is not null)
            {
                var output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit(500);
                if (Uri.TryCreate(output, UriKind.Absolute, out var serviceUri))
                    return serviceUri.ToString().TrimEnd('/') + "/api";
            }
        }
        catch { }

        var configured = Environment.GetEnvironmentVariable("OPENCODE_BASE_URL");
        if (Uri.TryCreate(configured, UriKind.Absolute, out var configuredUri) && !configuredUri.IsLoopback)
            return configured!;

        return "https://opencode.ai/inference/v1";
    }
}
