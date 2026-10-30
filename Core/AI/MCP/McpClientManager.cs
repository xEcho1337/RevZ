using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace RevZ.Core.AI.MCP;

public sealed class McpClientManager
{
    public Task<bool> ConnectRevbroHttpAsync(string endpoint)
        => Task.FromResult(ConfigureOpenCode(endpoint));

    private static bool ConfigureOpenCode(string endpoint)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var envConfig = Environment.GetEnvironmentVariable("OPENCODE_CONFIG");
        var path = Path.Combine(home, ".config", "opencode", "opencode.jsonc");
        var altPath = Path.Combine(home, ".config", "opencode", "opencode.json");

        var actualPath = path;

        if (!string.IsNullOrWhiteSpace(envConfig)) actualPath = envConfig;
        else if (File.Exists(altPath)) actualPath = altPath;

        try
        {
            var config = File.Exists(actualPath) ? File.ReadAllText(actualPath) : "{}";
            var root = JsonNode.Parse(
                config,
                nodeOptions: null,
                documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                }) as JsonObject ?? new JsonObject();
            var mcp = root["mcp"] as JsonObject ?? new JsonObject();
            var servers = mcp["servers"] as JsonObject ?? new JsonObject();

            // TODO: make this optional & configurable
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

            var directory = Path.GetDirectoryName(actualPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var temporaryPath = actualPath + ".tmp";
            File.WriteAllText(temporaryPath,
                root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
            File.Move(temporaryPath, actualPath, overwrite: true);
            ReloadOpenCode();
            return true;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Unable to configure OpenCode MCP: {exception.Message}");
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
