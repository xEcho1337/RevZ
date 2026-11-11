using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using RevZ.Config;

namespace RevZ.Core.AI;

public class AiConfig
{
    // Legacy single-provider fields are kept for callers that construct LlmConfig directly.
    public string BaseUrl { get; init; } = "";
    public string? ApiKey { get; init; }
    public string Model { get; init; } = "";
    public AiProviderProtocol Protocol { get; init; } = AiProviderProtocol.OpenCode;
    public IReadOnlyList<AiProviderDefinition> Providers { get; init; } = [];

    public static AiConfig FromEnvironment() => new()
    {
        BaseUrl = IsOpenCodeDisabled() ? "" : ResolveOpenCodeBaseUrl(),
        ApiKey = IsOpenCodeDisabled() ? null : OpenCodeCredentials.Resolve(),
        Model = GetEnvironmentModel()
                ?? "",
        Protocol = AiProviderProtocol.OpenCode,
        Providers = AiProviderRegistry.FromEnvironment()
    };

    private static string? GetEnvironmentModel()
    {
        return IsOpenCodeDisabled() ? null : Environment.GetEnvironmentVariable("OPENCODE_MODEL");
    }

    private static bool IsOpenCodeDisabled() => ConfigManager.CurrentConfig.AiProviders?.Any(provider =>
        string.Equals(provider.Id, "opencode", StringComparison.OrdinalIgnoreCase)
        && !provider.Enabled) == true;

    private static string ResolveOpenCodeBaseUrl()
    {
        var server = Environment.GetEnvironmentVariable("OPENCODE_SERVER_URL");
        if (Uri.TryCreate(server, UriKind.Absolute, out _))
            return server;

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
        catch
        {
            // ignored
        }

        var configured = Environment.GetEnvironmentVariable("OPENCODE_BASE_URL");
        if (Uri.TryCreate(configured, UriKind.Absolute, out var configuredUri) && !configuredUri.IsLoopback)
            return configured;

        return "https://opencode.ai/inference/v1";
    }
}
