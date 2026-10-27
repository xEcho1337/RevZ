using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia.Platform;

namespace RevZ.Theme;

public static class ThemeLoader
{
    private static readonly string[] BuiltInFiles =
    [
        "GitHubDark.json",
        "HelloKitty.json",
        "Ocean.json",
        "White.json",
        "Catppuccin.json"
    ];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    public static string ThemesDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevZ", "themes");

    public static IReadOnlyList<ThemeDefinition> LoadAll()
    {
        var themes = LoadBuiltInThemes().ToList();
        if (!Directory.Exists(ThemesDirectory))
            return themes;

        foreach (var path in Directory.EnumerateFiles(ThemesDirectory, "*.json"))
        {
            if (!TryRead(path, out var theme, out _))
                continue;

            themes.RemoveAll(existing => string.Equals(existing.Id, theme!.Id, StringComparison.OrdinalIgnoreCase));
            themes.Add(theme!);
        }

        return themes;
    }

    public static bool Import(string sourcePath, out ThemeDefinition? theme, out string? error)
    {
        theme = null;
        error = null;
        if (!TryRead(sourcePath, out theme, out error))
            return false;

        try
        {
            Directory.CreateDirectory(ThemesDirectory);
            var destination = Path.Combine(ThemesDirectory, $"{theme!.Id}.json");
            if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                File.Copy(sourcePath, destination, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            theme = null;
            return false;
        }
    }

    private static bool TryRead(string path, out ThemeDefinition? theme, out string? error)
    {
        try
        {
            return TryDeserialize(File.ReadAllText(path), path, out theme, out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            theme = null;
            error = ex.Message;
            return false;
        }
    }

    private static bool TryReadResource(string fileName, out ThemeDefinition? theme, out string? error)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri($"avares://RevZ/Assets/Themes/{fileName}"));
            using var reader = new StreamReader(stream);
            return TryDeserialize(reader.ReadToEnd(), fileName, out theme, out error);
        }
        catch (Exception ex)
        {
            theme = null;
            error = ex.Message;
            return false;
        }
    }

    private static IEnumerable<ThemeDefinition> LoadBuiltInThemes()
    {
        foreach (var fileName in BuiltInFiles)
        {
            if (TryReadResource(fileName, out var theme, out _))
                yield return theme!;
        }
    }

    private static bool TryDeserialize(string json, string source, out ThemeDefinition? theme, out string? error)
    {
        theme = null;
        error = null;
        try
        {
            theme = JsonSerializer.Deserialize<ThemeDefinition>(json, JsonOptions);
            if (theme is null || string.IsNullOrWhiteSpace(theme.Id) || string.IsNullOrWhiteSpace(theme.Name))
                throw new InvalidDataException("The theme must define a non-empty id and name.");

            ValidateColors(theme);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException or FormatException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void ValidateColors(ThemeDefinition theme)
    {
        foreach (var color in EnumerateColors(theme))
        {
            if (string.IsNullOrWhiteSpace(color))
                throw new InvalidDataException("The theme contains an empty color value.");
            _ = Avalonia.Media.Color.Parse(color);
        }
    }

    private static IEnumerable<string> EnumerateColors(ThemeDefinition theme)
    {
        foreach (var property in typeof(ThemePalette).GetProperties())
            yield return (string)property.GetValue(theme.Colors)!;
        foreach (var property in typeof(SyntaxPalette).GetProperties())
            yield return (string)property.GetValue(theme.Syntax)!;
    }
}
