using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using MyBibleApp.Models;

namespace MyBibleApp.Services;

/// <summary>
/// The paragraph list for layout engine v5+: each paragraph says what it is, so the reader can set it like a book.
/// It is a separate pass over the USX, so the lists that earlier journals were drawn on stay as they are.
/// Words are spaced as the source spaces them, so load the document with <see cref="LoadOptions.PreserveWhitespace"/>.
/// </summary>
internal static class UsxTypographyParagraphs
{
    private const char NarrowNoBreakSpace = '\u202F';

    // Stands for the space after a verse number while the text is read: unlike a no-break space in the source, it
    // takes the place of any white space that follows.
    private const char NumberGap = '\uE000';

    internal static IReadOnlyList<BibleParagraph> Build(XElement usxRoot)
    {
        var paragraphs = new List<BibleParagraph> { Line(BookTitle(usxRoot), TypographyKind.BookTitle) };
        var chapter = 1;
        var verse = 1;
        var inFrontMatter = true;
        var chapterNumberPending = false;
        var stanzaBreakPending = false;
        var introductionEnd = 0; // where the divider goes: after the last introduction paragraph
        string? previousStyle = null;

        foreach (var element in usxRoot.Elements())
        {
            if (element.Name.LocalName == "chapter")
            {
                if (int.TryParse(element.Attribute("number")?.Value, out var number))
                {
                    chapter = number;
                    verse = 1;
                    chapterNumberPending = true;
                    inFrontMatter = false;
                }

                previousStyle = null; // a book division at the end of one chapter says nothing about the next
                continue;
            }

            if (element.Name.LocalName != "para")
            {
                continue;
            }

            var style = element.Attribute("style")?.Value ?? string.Empty;
            var followsBookDivision = previousStyle is not null && IsBookDivision(previousStyle);
            previousStyle = style;

            if (style == "b")
            {
                stanzaBreakPending = true;
                continue;
            }

            // The copyright line, the chapter label and the file's own metadata are not shown.
            if (style is "rem" or "cl" or "ide" or "sts" or "usfm" || IsNumberedRunningHeader(style))
            {
                continue;
            }

            var introKind = inFrontMatter ? IntroductionKind(style) : TypographyKind.None;
            if (introKind == TypographyKind.None && UsxBibleParser.IsNonReadingStyle(style))
            {
                continue;
            }

            var startVerse = FirstVerseNumber(element);
            var footnotes = new List<BibleFootnote>();
            var text = ReadText(element, footnotes, ref verse);
            if (introKind == TypographyKind.IntroBullet && text.StartsWith(':'))
            {
                text = text[1..].TrimStart();
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            // Nor is the chapter range under a book division. A real superscription there has verse text or no numbers.
            if (style is "d" or "mr" && followsBookDivision && IsRangeLine(element, text))
            {
                continue;
            }

            var kind = introKind != TypographyKind.None ? introKind : BodyKind(style);
            var indent = kind is TypographyKind.Poetry or TypographyKind.ListItem ? IndentLevel(style) : 0;
            var takesChapterNumber = chapterNumberPending && kind is TypographyKind.Superscription or TypographyKind.Prose
                or TypographyKind.Poetry or TypographyKind.Selah or TypographyKind.ListItem;

            paragraphs.Add(Line(text, kind) with
            {
                ChapterDropCap = takesChapterNumber ? chapter : null,
                StartChapter = chapter,
                StartVerse = startVerse ?? verse,
                Footnotes = footnotes,
                IndentLevel = indent,
                StanzaBreakBefore = stanzaBreakPending,
                IsPoetry = kind is TypographyKind.Poetry or TypographyKind.Selah,
                // Selah sits at level 2 in the older lists too.
                PoetryIndentLevel = kind == TypographyKind.Selah ? 2 : kind == TypographyKind.Poetry ? indent : 0
            });

            stanzaBreakPending = false;
            chapterNumberPending &= !takesChapterNumber;
            if (introKind != TypographyKind.None)
            {
                introductionEnd = paragraphs.Count;
            }
        }

        if (introductionEnd > 0)
        {
            paragraphs.Insert(introductionEnd, Line(string.Empty, TypographyKind.IntroDivider));
        }

        return paragraphs;
    }

    private static BibleParagraph Line(string text, TypographyKind kind) => new(text, null, 1, 1, [])
    {
        Kind = kind,
        IsHeading = kind is TypographyKind.SectionHeading or TypographyKind.Superscription or TypographyKind.BookDivision
            or TypographyKind.AcrosticHeading or TypographyKind.BookTitle or TypographyKind.IntroHeading
            or TypographyKind.IntroDivider,
        IsParallelReference = kind == TypographyKind.CrossReference
    };

    /// <summary>The main title, else the running header, else what the book element says.</summary>
    private static string BookTitle(XElement usxRoot)
    {
        string? TextOfFirst(params string[] styles)
        {
            var verse = 1;
            var element = usxRoot.Elements().FirstOrDefault(x =>
                x.Name.LocalName == "para" && styles.Contains(x.Attribute("style")?.Value));
            var text = element is null ? string.Empty : ReadText(element, [], ref verse);
            return text.Length > 0 ? text : null;
        }

        var book = usxRoot.Elements().FirstOrDefault(x => x.Name.LocalName == "book");
        var name = UsxBibleParser.CollapseWhitespace(book?.Value);
        return TextOfFirst("mt1", "mt") ?? TextOfFirst("h")
            ?? (name.Length > 0 ? name : book?.Attribute("code")?.Value ?? "UNK");
    }

    // Introduction styles all start with "i" (imt, is1, ip, ili1, io1, ...).
    private static TypographyKind IntroductionKind(string style)
    {
        if (style.StartsWith("imt", StringComparison.Ordinal) || style.StartsWith("is", StringComparison.Ordinal))
        {
            return TypographyKind.IntroHeading;
        }

        if (style.StartsWith("ili", StringComparison.Ordinal) || style.StartsWith("io", StringComparison.Ordinal))
        {
            return TypographyKind.IntroBullet;
        }

        return style.StartsWith('i') ? TypographyKind.IntroText : TypographyKind.None;
    }

    // h1, h2, ... ("h" itself is left to the older lists' rule).
    private static bool IsNumberedRunningHeader(string style) =>
        style.Length > 1 && style[0] == 'h' && style.Skip(1).All(char.IsAsciiDigit);

    private static bool IsBookDivision(string style) => style is "ms" or "ms1" or "ms2";

    private static bool IsRangeLine(XElement paragraph, string text) =>
        text.Any(char.IsDigit) && paragraph.Descendants().All(x => x.Name.LocalName != "verse");

    private static TypographyKind BodyKind(string style) => style switch
    {
        _ when IsBookDivision(style) => TypographyKind.BookDivision,
        "mr" or "cd" => TypographyKind.SectionHeading,
        "qa" => TypographyKind.AcrosticHeading,
        "r" => TypographyKind.CrossReference,
        "d" => TypographyKind.Superscription,
        "q" or "q1" or "q2" or "q3" or "q4" or "qc" or "qm" or "qm1" or "qm2" or "qm3" => TypographyKind.Poetry,
        "qr" => TypographyKind.Selah,
        "lf" => TypographyKind.ListItem,
        _ when style.StartsWith('s') => TypographyKind.SectionHeading,
        _ when style.StartsWith("li", StringComparison.Ordinal) || style.StartsWith("pi", StringComparison.Ordinal)
            => TypographyKind.ListItem,
        _ => TypographyKind.Prose
    };

    // The style's number (q2, li2), or 1 when it has none.
    private static int IndentLevel(string style) => char.IsAsciiDigit(style[^1]) ? style[^1] - '0' : 1;

    private static int? FirstVerseNumber(XElement paragraph)
    {
        var first = paragraph.Descendants().FirstOrDefault(x =>
            x.Name.LocalName == "verse" && x.Attribute("eid") is null && x.Attribute("number") is not null);
        return int.TryParse(first?.Attribute("number")?.Value, out var number) ? number : null;
    }

    private static string ReadText(XElement paragraph, List<BibleFootnote> footnotes, ref int verse)
    {
        var text = new StringBuilder();
        foreach (var node in paragraph.Nodes())
        {
            Append(node, text, footnotes, ref verse);
        }

        // Only plain spaces: a narrow no-break space belongs to its verse number.
        return text.ToString().TrimEnd(' ').Replace(NumberGap, NarrowNoBreakSpace);
    }

    private static void Append(XNode node, StringBuilder text, List<BibleFootnote> footnotes, ref int verse)
    {
        if (node is XText source)
        {
            AppendSource(text, source.Value);
            return;
        }

        if (node is not XElement element)
        {
            return;
        }

        switch (element.Name.LocalName)
        {
            case "verse":
                var number = element.Attribute("number")?.Value;
                if (element.Attribute("eid") is not null || string.IsNullOrWhiteSpace(number))
                {
                    return;
                }

                if (int.TryParse(number, out var parsed))
                {
                    verse = parsed;
                }

                // The chapter number stands for verse 1.
                if (number != "1")
                {
                    if (text.Length > 0 && text[^1] is not (' ' or '\u00A0' or NarrowNoBreakSpace))
                    {
                        text.Append(' ');
                    }

                    text.Append(UsxBibleParser.ToSuperscript(number)).Append(NumberGap);
                }

                return;

            case "note":
                // The footnote is kept, but its marker does not go into the text.
                var footnote = UsxBibleParser.ExtractFootnoteText(element);
                if (!string.IsNullOrWhiteSpace(footnote))
                {
                    var marker = UsxBibleParser.ToSuperscript((footnotes.Count + 1).ToString());
                    footnotes.Add(new BibleFootnote(marker, footnote));
                }

                return;

            case "optbreak":
                AppendSpace(text);
                return;
        }

        foreach (var child in element.Nodes())
        {
            Append(child, text, footnotes, ref verse);
        }
    }

    // Runs of white space become one space; where the source has none, none is added. No-break spaces stay as written.
    private static void AppendSource(StringBuilder text, string source)
    {
        foreach (var character in source)
        {
            if (IsBreakingSpace(character))
            {
                AppendSpace(text);
            }
            else
            {
                text.Append(character);
            }
        }
    }

    private static void AppendSpace(StringBuilder text)
    {
        if (text.Length > 0 && text[^1] != NumberGap && !IsBreakingSpace(text[^1]))
        {
            text.Append(' ');
        }
    }

    private static bool IsBreakingSpace(char character) =>
        char.IsWhiteSpace(character) && character is not ('\u00A0' or NarrowNoBreakSpace);
}
