using System.Collections.Generic;

namespace MyBibleApp.Models;

public sealed class BibleBook
{
    public BibleBook(string code, string title, IReadOnlyList<BibleParagraph> paragraphs, int verseCount)
    {
        Code = code;
        Title = title;
        Paragraphs = paragraphs;
        VerseCount = verseCount;
    }

    public string Code { get; }

    public string Title { get; }

    public IReadOnlyList<BibleParagraph> Paragraphs { get; }

    public int VerseCount { get; }

    private readonly IReadOnlyList<BibleParagraph>? _introLayoutParagraphs;

    /// <summary>
    /// The paragraphs for layout engine v4+, where a book introduction is shown as front matter. The same instance as
    /// <see cref="Paragraphs"/> for a book without an introduction.
    /// </summary>
    public IReadOnlyList<BibleParagraph> IntroLayoutParagraphs
    {
        get => _introLayoutParagraphs ?? Paragraphs;
        init => _introLayoutParagraphs = value;
    }

    /// <summary>The paragraphs for layout engine v5+, each marked with its <see cref="BibleParagraph.Kind"/>.</summary>
    public IReadOnlyList<BibleParagraph> TypographyParagraphs { get; init; } = [];
}

