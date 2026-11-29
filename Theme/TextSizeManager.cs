using System;
using Avalonia;

namespace RevZ.Theme;

/// <summary>
/// Keeps the code-oriented views in sync with the text-size preferences.
/// Like the UI/syntax theme split, the decompiler has its own scale, independent
/// from the one shared by the disassembly and hex views. Sizes are exposed as
/// application resources so controls that use <c>DynamicResource</c> update live.
/// </summary>
public static class TextSizeManager
{
    public const double DefaultScale = 1.0;
    public const double MinScale = 0.8;
    public const double MaxScale = 1.5;
    public const double Step = 0.1;

    /// <summary>Scale used by the disassembly and hex views.</summary>
    public static double Scale { get; private set; } = DefaultScale;

    /// <summary>Scale used by the decompiler editor.</summary>
    public static double DecompilerScale { get; private set; } = DefaultScale;

    /// <summary>Raised when <see cref="Scale"/> changes (disassembly and hex).</summary>
    public static event Action? Changed;

    /// <summary>Raised when <see cref="DecompilerScale"/> changes.</summary>
    public static event Action? DecompilerChanged;

    public static double DecompilerFontSize => 16 * DecompilerScale;
    public static double DecompilerSuggestionFontSize => 14 * DecompilerScale;

    public static double DisassemblyFontSize => 14 * Scale;
    public static double HexFontSize => 13 * Scale;
    public static double HexRowHeight => Math.Round(24 * Scale);
    public static double HexSelectionHeight => Math.Max(1, HexRowHeight - 2);
    public static double HexAsciiCharWidth => 10 * Scale;

    public static void SetScale(double scale)
    {
        if (!TryNormalize(Scale, scale, out var value))
            return;

        Scale = value;
        ApplyCodeResources();
        Changed?.Invoke();
    }

    public static void SetDecompilerScale(double scale)
    {
        if (!TryNormalize(DecompilerScale, scale, out var value))
            return;

        DecompilerScale = value;
        ApplyDecompilerResources();
        DecompilerChanged?.Invoke();
    }

    public static bool CanDecrease(double scale) => scale > MinScale + 0.001;
    public static bool CanIncrease(double scale) => scale < MaxScale - 0.001;
    public static string Format(double scale) => $"{Math.Round(scale * 100):0}%";

    public static void ApplyResources()
    {
        ApplyCodeResources();
        ApplyDecompilerResources();
    }

    private static void ApplyCodeResources()
    {
        if (Application.Current is null)
            return;

        var resources = Application.Current.Resources;
        resources["DisassemblyFontSize"] = DisassemblyFontSize;
        resources["HexFontSize"] = HexFontSize;
        resources["HexRowHeight"] = HexRowHeight;
        resources["HexSelectionHeight"] = HexSelectionHeight;
        resources["HexAsciiCharWidth"] = HexAsciiCharWidth;
    }

    private static void ApplyDecompilerResources()
    {
        if (Application.Current is null)
            return;

        var resources = Application.Current.Resources;
        resources["DecompilerFontSize"] = DecompilerFontSize;
        resources["DecompilerSuggestionFontSize"] = DecompilerSuggestionFontSize;
    }

    private static bool TryNormalize(double current, double requested, out double value)
    {
        value = Math.Clamp(Math.Round(requested, 2), MinScale, MaxScale);
        return Math.Abs(current - value) >= 0.0001;
    }
}