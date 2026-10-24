using System;

namespace Revbro.Core.LLM;

public class LlmConfig
{
    public string BaseUrl { get; init; } = "";
    public string? ApiKey { get; init; }
    public string Model { get; init; } = "";

    public static LlmConfig FromEnvironment() => new()
    {
        BaseUrl = Environment.GetEnvironmentVariable("OPENCODE_BASE_URL")
                  ?? "http://127.0.0.1:4096/",
        ApiKey = Environment.GetEnvironmentVariable("OPENCODE_API_KEY"),
        Model = Environment.GetEnvironmentVariable("OPENCODE_MODEL") ?? ""
    };
}
