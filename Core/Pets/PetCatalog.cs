using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Platform;

namespace RevZ.Core.Pets;

public sealed record PetDefinition(string Id, string Name, string AssetPath);

public static class PetCatalog
{
    public static IReadOnlyList<PetDefinition> All { get; } = AssetLoader
        .GetAssets(new Uri("avares://RevZ/Assets/Pets/"), null)
        .Where(uri => uri.AbsolutePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
        .Select(uri =>
        {
            var name = Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(uri.AbsolutePath));
            return new PetDefinition(name.ToLowerInvariant(), name.Replace('-', ' ').Replace('_', ' '), uri.ToString());
        })
        .OrderBy(pet => pet.Name, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static PetDefinition? Find(string? id)
        => All.FirstOrDefault(pet => string.Equals(pet.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? All.FirstOrDefault();
}
