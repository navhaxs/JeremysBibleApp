using System.Collections.Generic;

namespace MyBibleApp.Models;

/// <summary>Lines ahead of chapter 1 that are drawn differently from ordinary text (layout engine v4+).</summary>
public enum FrontMatterKind
{
    None,
    Title,
    Heading,
    Copyright
}

public sealed record BibleParagraph(string Text, int? ChapterDropCap, int StartChapter, int StartVerse, IReadOnlyList<BibleFootnote> Footnotes)
{
    public bool HasChapterDropCap => ChapterDropCap.HasValue;

    public string ChapterDropCapText => ChapterDropCap?.ToString() ?? string.Empty;

    // Layout engine v3+: when a chapter opens with body text there is no heading for the chapter number to sit
    // beside, so it gets its own line above the text instead of indenting every line of the paragraph.
    // Chapters that open with a heading (or cross-reference line) keep the number inline beside it.
    // (Computed from existing fields, so they don't affect record equality.)
    public bool HasStackedChapterNumber => HasChapterDropCap && IsBodyText;

    public bool HasInlineChapterNumber => HasChapterDropCap && !IsBodyText;

    public bool HasFootnotes => Footnotes.Count > 0;

    public FrontMatterKind FrontMatter { get; init; }

    public bool IsBookTitle => FrontMatter == FrontMatterKind.Title;

    public bool IsIntroHeading => FrontMatter == FrontMatterKind.Heading;

    public bool IsCopyright => FrontMatter == FrontMatterKind.Copyright;

    public bool IsHeading { get; init; }

    public bool IsParallelReference { get; init; }

    public bool IsPoetry { get; init; }

    // 0 = q1 in USX, 1 = q1, 2 = q2, 3 = q3 (set by parser).
    public int PoetryIndentLevel { get; init; }

    // 0 = prose layout (v1 journals or non-poetry). 1/2/3 = q1/q2/q3 compact with indent.
    // Set by MainView when adding paragraphs to the windowed display list based on layout version.
    public int EffectivePoetryLevel { get; init; }

    // Layout v4+: the number and heading that open a chapter share a baseline. Set by MainView when adding
    // paragraphs to the windowed display list, like EffectivePoetryLevel.
    public bool ChapterTitleOnBaseline { get; init; }

    public bool IsBodyText => !IsHeading && !IsParallelReference;

    public IList<BibleInkStroke> InkStrokes { get; init; } = [];
}

