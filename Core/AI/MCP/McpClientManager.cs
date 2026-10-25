using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Revbro.Core.AI.MCP;

public sealed class McpClientManager
{
    private readonly HttpClient _http = new();

    public async Task<bool> ConnectRevbroAsync(string binaryPath)
    {
        if (string.IsNullOrWhiteSpace(binaryPath) || !File.Exists(binaryPath)) return false;
        var executable = Environment.ProcessPath ?? "Revbro";
        var command = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? new[] { executable, Assembly.GetEntryAssembly()?.Location ?? "Revbro.dll", "--mcp", "--binary", binaryPath }
            : ResolveFrameworkCommand(executable, binaryPath);

        if (ConfigureOpenCode(command)) return true;
        var server = ResolveServerUrl();
        var password = OpenCodeCredentials.ResolveServerPassword();
        if (server is null || string.IsNullOrWhiteSpace(password)) return false;
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"opencode:{password}"));
        var root = server.TrimEnd('/').EndsWith("/api", StringComparison.OrdinalIgnoreCase)
            ? server.TrimEnd('/')[..^4] : server.TrimEnd('/');
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{root}/mcp?directory={Uri.EscapeDataString(Environment.CurrentDirectory)}")
        {
            Content = JsonContent.Create(new { name = "revbro", config = new { type = "local", command, cwd = Environment.CurrentDirectory, enabled = true } })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        using var response = await _http.SendAsync(request);
        return response.IsSuccessStatusCode;
    }

    private static string[] ResolveFrameworkCommand(string executable, string binaryPath)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("DOTNET_HOST_PATH"),
            Path.Combine(home, ".local/share/JetBrains/Toolbox/apps/rider/lib/ReSharperHost/linux-x64/dotnet/dotnet"),
            "/usr/bin/dotnet"
        };
        var host = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));
        return host is null
            ? new[] { executable, "--mcp", "--binary", binaryPath }
            : new[] { host, Assembly.GetEntryAssembly()?.Location ?? executable, "--mcp", "--binary", binaryPath };
    }

    private static bool ConfigureOpenCode(string[] command)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Environment.GetEnvironmentVariable("OPENCODE_CONFIG") ?? Path.Combine(home, ".config", "opencode", "opencode.jsonc");
        try
        {
            var root = JsonNode.Parse(File.Exists(path) ? File.ReadAllText(path) : "{}") as JsonObject ?? new JsonObject();
            var mcp = root["mcp"] as JsonObject ?? new JsonObject();
            mcp["revbro"] = new JsonObject
            {
                ["type"] = "local",
                ["command"] = new JsonArray(command.Select(value => JsonValue.Create(value)).ToArray()),
                ["enabled"] = true,
                ["cwd"] = Environment.CurrentDirectory
            };
            root["mcp"] = mcp;
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            EnsureServiceRunning();
            ReloadOpenCode();
            return true;
        }
        catch { return false; }
    }

    private static void ReloadOpenCode()
    {
        try
        {
            var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".opencode", "bin", "opencode");
            if (!File.Exists(executable)) executable = "opencode";
            using var process = Process.Start(new ProcessStartInfo { FileName = executable, Arguments = "reload", UseShellExecute = false, CreateNoWindow = true });
            process?.WaitForExit(1500);
        }
        catch { }
    }

    private static void EnsureServiceRunning()
    {
        if (ResolveServerUrl() is not null)
            return;

        try
        {
            var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".opencode", "bin", "opencode");
            if (!File.Exists(executable)) executable = "opencode";
            Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "serve --service",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            for (var attempt = 0; attempt < 12 && ResolveServerUrl() is null; attempt++)
                Thread.Sleep(250);
        }
        catch { }
    }

    private static string? ResolveServerUrl()
    {
        var configured = Environment.GetEnvironmentVariable("OPENCODE_SERVER_URL");
        if (Uri.TryCreate(configured, UriKind.Absolute, out var configuredUri)) return configuredUri.ToString().TrimEnd('/');
        try
        {
            var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".opencode", "bin", "opencode");
            if (!File.Exists(executable)) executable = "opencode";
            using var process = Process.Start(new ProcessStartInfo { FileName = executable, Arguments = "service status", RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            var output = process?.StandardOutput.ReadToEnd().Trim();
            process?.WaitForExit(1000);
            return Uri.TryCreate(output, UriKind.Absolute, out var uri) ? uri.ToString().TrimEnd('/') + "/api" : null;
        }
        catch { return null; }
    }
}
