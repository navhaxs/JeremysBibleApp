using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;

namespace MyBibleApp.Models;

/// <summary>A font the reader can pick for Bible text.</summary>
/// <param name="Label">Shown in the picker and stored in journals (matched by FromJournal): renaming one changes how they render.</param>
public sealed record ReadingFont(string Id, string Label, string FamilyUri)
{
    private const string Folder = "avares://MyBibleApp/Assets/Fonts/";

    // Inter comes from the Avalonia.Fonts.Inter package, which every host registers with WithInterFont().
    private static readonly ReadingFont Inter = new("inter", "Inter", "fonts:Inter#Inter");

    /// <summary>The choices, in picker order. The first is the default.</summary>
    public static IReadOnlyList<ReadingFont> All { get; } =
    [
        new("source-serif-4", "Source Serif 4", Folder + "SourceSerif4#Source Serif 4"),
        new("literata", "Literata", Folder + "Literata#Literata"),
        new("eb-garamond", "EB Garamond", Folder + "EBGaramond#EB Garamond"),
        Inter,
    ];

    public static ReadingFont Default => All[0];

    public FontFamily Family { get; } = new(FamilyUri);

    public static ReadingFont GetById(string? id) => All.FirstOrDefault(f => f.Id == id) ?? Default;

    /// <summary>The family for the font name a journal stores: one of the labels here, or any other family name.</summary>
    public static FontFamily FromJournal(string? family)
    {
        if (string.IsNullOrWhiteSpace(family)) return Inter.Family;
        return All.FirstOrDefault(f => f.Label == family)?.Family ?? new FontFamily(family);
    }
}
