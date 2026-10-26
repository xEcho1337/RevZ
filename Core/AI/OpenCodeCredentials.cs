using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Revbro.Core.AI;

internal static class OpenCodeCredentials
{
    public static string? ResolveServerPassword()
    {
        var explicitPassword = Environment.GetEnvironmentVariable("OPENCODE_PASSWORD");
        if (!string.IsNullOrWhiteSpace(explicitPassword))
            return explicitPassword;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Environment.GetEnvironmentVariable("OPENCODE_SERVICE_FILE")
                   ?? Path.Combine(home, ".config", "opencode", "service.json");
        try
        {
            var credentials = JsonSerializer.Deserialize<ServiceCredentials>(File.ReadAllText(path));
            return credentials?.Password;
        }
        catch
        {
            return null;
        }
    }

    public static string? Resolve()
    {
        var explicitToken = Environment.GetEnvironmentVariable("OPENCODE_AUTH_TOKEN");
        if (!string.IsNullOrWhiteSpace(explicitToken))
            return explicitToken;

        // The v2 CLI stores the currently selected Console credential in the
        // database. Prefer it over auth.json, which can contain an expired key
        // left by an earlier login.
        var databaseToken = ReadActiveCredentialToken();
        if (!string.IsNullOrWhiteSpace(databaseToken))
            return databaseToken;

        var authFileToken = ReadAuthFileToken();
        if (!string.IsNullOrWhiteSpace(authFileToken))
            return authFileToken;

        return Environment.GetEnvironmentVariable("OPENCODE_API_KEY");
    }

    private static string? ReadAuthFileToken()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Environment.GetEnvironmentVariable("OPENCODE_AUTH_FILE")
                   ?? Path.Combine(home, ".local", "share", "opencode", "auth.json");
        if (!File.Exists(path))
            return null;

        try
        {
            var credentials = JsonSerializer.Deserialize<Dictionary<string, AuthCredential>>(File.ReadAllText(path));
            return credentials?.TryGetValue("opencode", out var provider) == true ? provider.Key : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadActiveCredentialToken()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var database = Environment.GetEnvironmentVariable("OPENCODE_DB_PATH")
                       ?? Path.Combine(home, ".local", "share", "opencode", "opencode.db");
        if (!File.Exists(database))
            return null;

        try
        {
            var query = "select value from credential where active=1 order by time_updated desc;";
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "sqlite3",
                Arguments = $"-readonly -noheader {Quote(database)} {Quote(query)}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is null)
                return null;

            var value = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(1500);
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(value))
                return null;

            foreach (var line in value.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var credential = JsonSerializer.Deserialize<DatabaseCredential>(line);
                if (credential?.Type == "key" && !string.IsNullOrWhiteSpace(credential.Key))
                    return credential.Key;
                if (credential?.Type == "oauth" && !string.IsNullOrWhiteSpace(credential.Access))
                    return credential.Access;
            }
        }
        catch
        {
            // sqlite3 is optional. Environment-based credentials remain supported.
        }

        return null;
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    private sealed class ServiceCredentials
    {
        [JsonPropertyName("password")]
        public string? Password { get; init; }
    }

    private sealed class AuthCredential
    {
        [JsonPropertyName("key")]
        public string? Key { get; init; }
    }

    private sealed class DatabaseCredential
    {
        [JsonPropertyName("type")]
        public string? Type { get; init; }
        [JsonPropertyName("key")]
        public string? Key { get; init; }
        [JsonPropertyName("access")]
        public string? Access { get; init; }
    }
}
