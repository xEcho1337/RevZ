using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using RevZ.Theme;

namespace RevZ.Views;

/// <summary>
/// Shared theme import flow, used by the application menu and by the
/// "Upload your own" card in Settings.
/// </summary>
public static class ThemeImport
{
    /// <summary>
    /// Asks the user for a theme file, imports it and reloads the theme list.
    /// Returns the imported theme from the reloaded list, or <c>null</c> if the
    /// user cancelled or the file was invalid (an error dialog is shown).
    /// </summary>
    public static async Task<ThemeDefinition?> PickAndImportAsync(Window owner)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import theme",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("RevZ theme") { Patterns = ["*.json"] }
            ]
        });

        var path = files.FirstOrDefault()?.TryGetLocalPath();

        if (string.IsNullOrWhiteSpace(path))
            return null;

        if (!ThemeLoader.Import(path, out var imported, out var error))
        {
            await RevZ.Utils.DialogUtils.ShowErrorAsync("Theme import failed", error ?? "The theme file is invalid.", owner);
            return null;
        }

        Themes.ReplaceAll(ThemeLoader.LoadAll());
        return Themes.All.FirstOrDefault(candidate => candidate.Id == imported!.Id);
    }
}