using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Avalonia.Styling;

namespace MyBibleApp.Models;

/// <summary>
/// Describes a selectable app theme: base variant (Light/Dark) plus optional
/// tint colours for the background and foreground.
/// </summary>
public sealed class AppTheme
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required ThemeVariant Variant { get; init; }

    /// <summary>Swatch colour shown in the picker UI.</summary>
    public required Color SwatchColor { get; init; }

    /// <summary>Optional override for the page background.</summary>
    public Color? BackgroundOverride { get; init; }

    /// <summary>Optional override for the main foreground / text colour.</summary>
    public Color? ForegroundOverride { get; init; }

    /// <summary>Reading text that is quieter than the body text.</summary>
    public required Color MutedColor { get; init; }

    /// <summary>Reading text that is quieter still than <see cref="MutedColor"/>.</summary>
    public required Color LightColor { get; init; }

    /// <summary>Dividing lines on the reading page.</summary>
    public required Color RuleColor { get; init; }

    // ── Predefined themes ────────────────────────────────────────────────────

    public static readonly AppTheme LightWhite = new()
    {
        Id = "light-white",
        Label = "Light",
        Variant = ThemeVariant.Light,
        SwatchColor = Color.Parse("#FFFFFF"),
        MutedColor = Color.Parse("#6F6F6F"),
        LightColor = Color.Parse("#A9A9A9"),
        RuleColor = Color.Parse("#D8D8D8"),
    };

    public static readonly AppTheme LightSepia = new()
    {
        Id = "light-sepia",
        Label = "Sepia",
        Variant = ThemeVariant.Light,
        SwatchColor = Color.Parse("#F5EDDA"),
        BackgroundOverride = Color.Parse("#F5EDDA"),
        ForegroundOverride = Color.Parse("#3B3228"),
        MutedColor = Color.Parse("#7D6F5C"),
        LightColor = Color.Parse("#B3A488"),
        RuleColor = Color.Parse("#DDD0B4"),
    };

    public static readonly AppTheme LightWarm = new()
    {
        Id = "light-warm",
        Label = "Warm",
        Variant = ThemeVariant.Light,
        SwatchColor = Color.Parse("#F5F0EF"),
        BackgroundOverride = Color.Parse("#F5F0EF"),
        ForegroundOverride = Color.Parse("#46413C"),
        MutedColor = Color.Parse("#7B746F"),
        LightColor = Color.Parse("#ACA8A5"),
        RuleColor = Color.Parse("#DDD5D2"),
    };

    public static readonly AppTheme DarkGrey = new()
    {
        Id = "dark-grey",
        Label = "Dark",
        Variant = ThemeVariant.Dark,
        SwatchColor = Color.Parse("#2D2D2D"),
        MutedColor = Color.Parse("#8F8A86"),
        LightColor = Color.Parse("#6D6965"),
        RuleColor = Color.Parse("#3D3A38"),
    };

    public static readonly AppTheme DarkBlack = new()
    {
        Id = "dark-black",
        Label = "Black",
        Variant = ThemeVariant.Dark,
        SwatchColor = Color.Parse("#000000"),
        BackgroundOverride = Color.Parse("#000000"),
        ForegroundOverride = Color.Parse("#E0E0E0"),
        MutedColor = Color.Parse("#8A8A8A"),
        LightColor = Color.Parse("#666666"),
        RuleColor = Color.Parse("#333333"),
    };

    public static IReadOnlyList<AppTheme> All { get; } =
    [
        LightWhite,
        LightSepia,
        LightWarm,
        DarkGrey,
        DarkBlack,
    ];

    public static AppTheme GetById(string? id) =>
        All.FirstOrDefault(t => t.Id == id) ?? LightWhite;
}
