using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Revbro.Core.AI.MCP;

public sealed class McpClientManager
{
    public Task<bool> ConnectRevbroHttpAsync(string endpoint)
        => Task.FromResult(ConfigureOpenCode(endpoint));

    private static bool ConfigureOpenCode(string endpoint)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Environment.GetEnvironmentVariable("OPENCODE_CONFIG")
                   ?? Path.Combine(home, ".config", "opencode", "opencode.jsonc");
        try
        {
            var config = File.Exists(path) ? File.ReadAllText(path) : "{}";
            var root = JsonNode.Parse(config) as JsonObject ?? new JsonObject();
            var mcp = root["mcp"] as JsonObject ?? new JsonObject();
            var servers = mcp["servers"] as JsonObject ?? new JsonObject();

            servers["revbro"] = new JsonObject
            {
                ["type"] = "remote",
                ["url"] = endpoint,
                ["disabled"] = false,
                ["codemode"] = false
            };
            mcp["servers"] = servers;
            mcp.Remove("revbro");
            root["mcp"] = mcp;

            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            ReloadOpenCode();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ReloadOpenCode()
    {
        try
        {
            var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".opencode", "bin", "opencode");

            if (!File.Exists(executable))
                executable = "opencode";

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "reload",
                UseShellExecute = false,
                CreateNoWindow = true
            });

            process?.WaitForExit(1500);
        }
        catch
        {
            // ignored
        }
    }
}
