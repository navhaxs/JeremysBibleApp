using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using MyBibleApp.Models;

namespace MyBibleApp.Services;

public sealed class UsxBibleParser
{
    private static readonly IReadOnlyDictionary<char, char> SuperscriptDigitMap = new Dictionary<char, char>
    {
        ['0'] = '\u2070',
        ['1'] = '\u00B9',
        ['2'] = '\u00B2',
        ['3'] = '\u00B3',
        ['4'] = '\u2074',
        ['5'] = '\u2075',
        ['6'] = '\u2076',
        ['7'] = '\u2077',
        ['8'] = '\u2078',
        ['9'] = '\u2079'
    };

    public BibleBook Parse(XDocument document)
    {
        var root = document.Root ?? throw new InvalidOperationException("USX document does not have a root element.");
        var bookElement = root.Elements().FirstOrDefault(x => x.Name.LocalName == "book");

        var code = bookElement?.Attribute("code")?.Value ?? "UNK";
        var title = CollapseWhitespace(bookElement?.Value) ?? code;

        var paragraphs = new List<BibleParagraph>();
        var currentChapter = 1;
        var currentVerse = 1;
        var chapterDropCapPending = true;
        var verseCount = 0;
        var frontMatter = new FrontMatter();

        foreach (var element in root.Elements())
        {
            if (element.Name.LocalName == "chapter" && element.Attribute("number") is not null)
            {
                if (int.TryParse(element.Attribute("number")?.Value, out var parsedChapter))
                {
                    currentChapter = parsedChapter;
                    currentVerse = 1; // titles ahead of verse 1 must not carry the last chapter's verse number
                    chapterDropCapPending = true;
                }

                frontMatter.Close(paragraphs.Count);
                continue;
            }

            if (element.Name.LocalName != "para")
            {
                continue;
            }

            var style = element.Attribute("style")?.Value;
            if (!frontMatter.IsClosed)
            {
                frontMatter.NoteTitle(style, CollapseWhitespace(element.Value));
            }

            if (IsNonReadingStyle(style))
            {
                if (!frontMatter.IsClosed && style!.StartsWith("imt", StringComparison.OrdinalIgnoreCase))
                {
                    frontMatter.AddHeading(CollapseWhitespace(element.Value));
                }

                continue;
            }

            var paragraph = BuildParagraph(element, ref currentVerse, ref verseCount);
            if (string.IsNullOrWhiteSpace(paragraph.Text))
            {
                continue;
            }

            var added = new BibleParagraph(paragraph.Text, chapterDropCapPending ? currentChapter : null, currentChapter, paragraph.StartVerse ?? currentVerse, paragraph.Footnotes)
            {
                IsHeading = IsHeadingStyle(style),
                IsParallelReference = IsParallelReferenceStyle(style),
                IsPoetry = IsPoetryStyle(style),
                PoetryIndentLevel = GetPoetryIndentLevel(style),
                InkStrokes = new List<BibleInkStroke>()
            };
            paragraphs.Add(added);
            if (!frontMatter.IsClosed)
            {
                frontMatter.Add(style, added);
            }

            chapterDropCapPending = false;
        }

        return new BibleBook(code, title, paragraphs, verseCount)
        {
            IntroLayoutParagraphs = frontMatter.Arrange(paragraphs),
            TypographyParagraphs = UsxTypographyParagraphs.Build(root)
        };
    }

    internal static string CollapseWhitespace(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        return string.Join(' ', input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static ParsedParagraph BuildParagraph(XElement paragraphElement, ref int currentVerse, ref int verseCount)
    {
        var builder = new StringBuilder();
        var footnotes = new List<BibleFootnote>();

        // Pre-scan for the first verse start element so StartVerse is always the
        // lowest verse number in the paragraph — even when it equals the already-
        // current verse (e.g. the very first verse of a book).
        int? startVerse = null;
        var firstVerseElement = paragraphElement
            .Descendants()
            .FirstOrDefault(e =>
                e.Name.LocalName == "verse" &&
                e.Attribute("eid") is null &&
                e.Attribute("number") is not null);
        if (firstVerseElement != null &&
            int.TryParse(firstVerseElement.Attribute("number")?.Value, out var firstVerseNumber))
        {
            startVerse = firstVerseNumber;
        }

        foreach (var node in paragraphElement.Nodes())
        {
            AppendNode(node, builder, footnotes, ref currentVerse, ref verseCount);
        }

        return new ParsedParagraph(builder.ToString(), footnotes, startVerse);
    }

    private static void AppendNode(XNode node, StringBuilder paragraphBuilder, List<BibleFootnote> footnotes, ref int currentVerse, ref int verseCount)
    {
        if (node is XText textNode)
        {
            AppendText(paragraphBuilder, CollapseWhitespace(textNode.Value));
            return;
        }

        if (node is not XElement element)
        {
            return;
        }

        if (element.Name.LocalName == "verse")
        {
            // USX verse end markers use the eid attribute and should not emit text.
            if (element.Attribute("eid") is not null)
            {
                return;
            }

            var verseNumber = element.Attribute("number")?.Value;
            if (string.IsNullOrWhiteSpace(verseNumber))
            {
                return;
            }

            if (int.TryParse(verseNumber, out var parsedVerse))
            {
                currentVerse = parsedVerse;
            }

            verseCount++;
            paragraphBuilder.Append(ToSuperscript(verseNumber));
            return;
        }

        if (element.Name.LocalName == "note")
        {
            var footnoteText = ExtractFootnoteText(element);
            if (string.IsNullOrWhiteSpace(footnoteText))
            {
                return;
            }

            var marker = ToSuperscript((footnotes.Count + 1).ToString());
            footnotes.Add(new BibleFootnote(marker, footnoteText));
            paragraphBuilder.Append(marker);
            return;
        }

        foreach (var child in element.Nodes())
        {
            AppendNode(child, paragraphBuilder, footnotes, ref currentVerse, ref verseCount);
        }
    }

    private static void AppendText(StringBuilder builder, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (builder.Length > 0 && !char.IsWhiteSpace(builder[^1]) && !IsSuperscript(builder[^1]) && !IsClosingPunctuation(text[0]))
        {
            builder.Append(' ');
        }

        builder.Append(text);
    }

    private static bool IsClosingPunctuation(char value)
    {
        return value is '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']' or '}' or '"' or '\'';
    }

    private static bool IsHeadingStyle(string? style)
    {
        if (string.IsNullOrWhiteSpace(style))
        {
            return false;
        }

        return style.StartsWith("s", StringComparison.OrdinalIgnoreCase)
            || style is "d" or "mr" or "ms";
    }

    private static bool IsParallelReferenceStyle(string? style)
    {
        return style?.Equals("r", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static bool IsPoetryStyle(string? style)
    {
        return style is "q1" or "q2" or "q3" or "qa" or "qr" or "qc";
    }

    private static int GetPoetryIndentLevel(string? style) => style switch
    {
        "q1" or "qa" or "qc" => 1,
        "q2" or "qr" => 2,
        "q3" => 3,
        _ => 0
    };

    internal static bool IsNonReadingStyle(string? style)
    {
        if (string.IsNullOrWhiteSpace(style))
        {
            return false;
        }

        // USX front matter and navigation metadata: not body-reading content.
        return style.Equals("h", StringComparison.OrdinalIgnoreCase)
            || style.StartsWith("toc", StringComparison.OrdinalIgnoreCase)
            || style.StartsWith("mt", StringComparison.OrdinalIgnoreCase)
            || style.StartsWith("imt", StringComparison.OrdinalIgnoreCase);
    }

    internal static string ExtractFootnoteText(XElement noteElement)
    {
        var ftChunks = noteElement
            .Descendants()
            .Where(x => x.Name.LocalName == "char" && x.Attribute("style")?.Value == "ft")
            .Select(x => CollapseWhitespace(x.Value))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();

        if (ftChunks.Count > 0)
        {
            return string.Join(' ', ftChunks);
        }

        return CollapseWhitespace(noteElement.Value);
    }

    private static bool IsSuperscript(char value)
    {
        return value is '\u2070' or '\u00B9' or '\u00B2' or '\u00B3' or '\u2074' or '\u2075' or '\u2076' or '\u2077' or '\u2078' or '\u2079';
    }

    internal static string ToSuperscript(string value)
    {
        var builder = new StringBuilder();
        foreach (var character in value)
        {
            builder.Append(SuperscriptDigitMap.TryGetValue(character, out var superscript) ? superscript : character);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Collects what stands ahead of the first chapter and arranges it for layout engine v4+: title, introduction
    /// and then the copyright line, none of them carrying a chapter number.
    /// </summary>
    private sealed class FrontMatter
    {
        private readonly List<BibleParagraph> _lines = [];
        private readonly List<BibleParagraph> _copyright = [];
        private string? _mainTitle;
        private string? _runningHeader;
        private bool _hasIntroduction;
        private int _paragraphCount;

        public bool IsClosed { get; private set; }

        /// <summary>The first chapter starts here: <paramref name="paragraphCount"/> paragraphs came before it.</summary>
        public void Close(int paragraphCount)
        {
            if (IsClosed)
            {
                return;
            }

            IsClosed = true;
            _paragraphCount = paragraphCount;
        }

        public void NoteTitle(string? style, string text)
        {
            if (style is "mt" or "mt1")
            {
                _mainTitle ??= text;
            }
            else if (style == "h")
            {
                _runningHeader ??= text;
            }
        }

        public void AddHeading(string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                _lines.Add(Line(text, FrontMatterKind.Heading));
            }
        }

        public void Add(string? style, BibleParagraph paragraph)
        {
            var line = paragraph with { ChapterDropCap = null };
            if (style == "rem")
            {
                _copyright.Add(line with { FrontMatter = FrontMatterKind.Copyright });
                return;
            }

            // Introduction styles all start with "i" (im, ip, ili1, is1, ...).
            if (style?.StartsWith('i') == true)
            {
                _hasIntroduction = true;
                if (style.StartsWith("is", StringComparison.Ordinal))
                {
                    line = line with { FrontMatter = FrontMatterKind.Heading };
                }
                else if (style.StartsWith("ili", StringComparison.Ordinal) && line.Text.StartsWith(':'))
                {
                    line = line with { Text = "• " + line.Text[1..].TrimStart() };
                }
            }

            _lines.Add(line);
        }

        public IReadOnlyList<BibleParagraph> Arrange(IReadOnlyList<BibleParagraph> paragraphs)
        {
            if (!IsClosed || !_hasIntroduction)
            {
                return paragraphs;
            }

            var arranged = new List<BibleParagraph>();
            var title = _mainTitle ?? _runningHeader;
            if (!string.IsNullOrWhiteSpace(title))
            {
                arranged.Add(Line(title, FrontMatterKind.Title));
            }

            arranged.AddRange(_lines);
            arranged.AddRange(_copyright);
            arranged.AddRange(paragraphs.Skip(_paragraphCount));
            return arranged;
        }

        private static BibleParagraph Line(string text, FrontMatterKind kind) =>
            new(text, null, 1, 1, []) { FrontMatter = kind };
    }

    private sealed record ParsedParagraph(string Text, IReadOnlyList<BibleFootnote> Footnotes, int? StartVerse);
}

