using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using RevZ.Core.AI;
using RevZ.Theme;

namespace RevZ.Config;

public static class ConfigManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ConfigDirectory { get; } =
        Path.GetDirectoryName(ThemeLoader.ThemesDirectory)!;

    public static string ConfigPath { get; } = Path.Combine(ConfigDirectory, "config.json");

    public static CurrentConfig CurrentConfig { get; } = Load();
    
    public static CurrentConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<CurrentConfig>(File.ReadAllText(ConfigPath), JsonOptions)
                    ?? new CurrentConfig();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"Unable to load RevZ configuration: {ex.Message}");
        }

        return new CurrentConfig();
    }

    public static void Save(CurrentConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            var temporaryPath = ConfigPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(config, JsonOptions));
            File.Move(temporaryPath, ConfigPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Unable to save RevZ configuration: {ex.Message}");
        }
    }
}

public sealed class CurrentConfig
{
    public string UITheme { get; set; } = "github-dark";
    public string DecompilerTheme { get; set; } = "github-dark";
    public string FunctionNaming { get; set; } = "revz"; // accepted: ghidra, ida, revz
    public bool DecompileOnDemand { get; set; }
    public bool PetEnabled { get; set; }
    public string SelectedPetId { get; set; } = "kirby";
    public double PetPositionX { get; set; } = 0.9;
    public double PetPositionY { get; set; } = 0.8;
    public bool AIPanelOpen { get; set; } = true;
    public bool FunctionsPanelOpen { get; set; }
    public bool SidebarOpen { get; set; } = true;
    public bool IsolatedPanels { get; set; } = true;
    public bool EarlyReturnStyle { get; set; }
    public bool DecompilerTextWrapping { get; set; }
    public bool ShowInstructionBytes { get; set; } = true;
    public double TextScale { get; set; } = 1.0;           // disassembly + hex
    public double DecompilerTextScale { get; set; } = 1.0; // decompiler editor
    public List<string> RecentFiles { get; set; } = [];
    public List<AiProviderSettings> AiProviders { get; set; } = [];
}

public sealed class AiProviderSettings
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string? ApiKey { get; set; }
    public AiProviderProtocol Protocol { get; set; } = AiProviderProtocol.OpenAiCompatible;
    public bool Enabled { get; set; } = true;
}
