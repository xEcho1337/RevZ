using System;
using System.Collections.Generic;

namespace Revbro.Core.LLM;

public class LlmConfig
{
    // Legacy single-provider fields are kept for callers that construct LlmConfig directly.
    public string BaseUrl { get; init; } = "";
    public string? ApiKey { get; init; }
    public string Model { get; init; } = "";
    public IReadOnlyList<Revbro.Core.Llm.LlmProviderDefinition> Providers { get; init; } = [];

    public static LlmConfig FromEnvironment() => new()
    {
        BaseUrl = Environment.GetEnvironmentVariable("OPENCODE_BASE_URL")
                  ?? "http://127.0.0.1:4096/",
        ApiKey = Environment.GetEnvironmentVariable("OPENCODE_API_KEY"),
        Model = Environment.GetEnvironmentVariable("OPENCODE_MODEL") ?? "",
        Providers = Revbro.Core.Llm.LlmProviderRegistry.FromEnvironment()
    };
}
