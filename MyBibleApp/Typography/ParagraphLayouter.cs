using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Media.TextFormatting;
using MyBibleApp.Models;
using MyBibleApp.Services;

namespace MyBibleApp.Typography;

/// <summary>
/// Sets one scripture paragraph (layout engine v5+): breaks it into lines and says where each goes. It needs no
/// control or visual tree, so heights can be had without building anything.
/// The numbers here are for body text of <see cref="BodySize"/> on lines of <see cref="LineHeight"/>, and scale with the
/// style's size and line height.
/// Changing any number here moves text under existing pen strokes: see "Layout engine versioning" in AGENTS.md.
/// </summary>
public static partial class ParagraphLayouter
{
    public const double BodySize = 19, LineHeight = 30, FootnotePitch = 24;

    private const double Indent = BodySize; // one poetry or list level
    private const double StanzaGap = 12;
    private const double NumberSize = 60, NumberLineHeight = 57;
    private const double NumberAbove = 32, NumberBelow = 4, NumberGap = 13;
    private const int DropCapLines = 2;
    private const double CapHeight = 0.66; // of a body capital, as a part of the text size

    // Ems. Less room than this and an indent, or text beside the chapter number, is given up.
    private const double MinLineEms = 3;

    private const char NarrowNoBreakSpace = '\u202F';

    /// <summary>How wide the space after a verse number is, as a part of the text size.</summary>
    private const double NarrowSpaceWidth = 0.125;

    private static readonly OpenTypeTag SmallCapsTag = OpenTypeTag.Parse("smcp");
    private static readonly FontFeatureCollection SmallCapsFeature = [FontFeature.Parse("smcp")];

    private enum Align { Left, Centre, Right }

    /// <summary>How a kind of paragraph is set. <c>First</c> and <c>Rest</c> indent the first and the wrapped lines.</summary>
    private readonly record struct Setting(double Size = BodySize, double LineHeight = LineHeight)
    {
        public double Above { get; init; }
        public double Below { get; init; }
        public double First { get; init; }
        public double Rest { get; init; }
        public double LetterSpacing { get; init; }
        public bool Bold { get; init; }
        public bool Italic { get; init; }
        public bool Muted { get; init; }
        public Align Align { get; init; }

        /// <param name="scale">Applied to sizes, indents and gaps.</param>
        /// <param name="leading">Applied to the line height on top of <paramref name="scale"/>.</param>
        public Setting Scaled(double scale, double leading) => this with
        {
            Size = Size * scale,
            LineHeight = LineHeight * scale * leading,
            Above = Above * scale,
            Below = Below * scale,
            First = First * scale,
            Rest = Rest * scale,
            LetterSpacing = LetterSpacing * scale
        };
    }

    private static Setting SettingFor(BibleParagraph paragraph)
    {
        var indent = Indent * paragraph.IndentLevel;
        return paragraph.Kind switch
        {
            TypographyKind.Poetry => new Setting(BodySize) { First = indent, Rest = indent + 2 * Indent },
            TypographyKind.ListItem => new Setting(BodySize) { First = indent, Rest = indent },
            TypographyKind.Selah => new Setting(BodySize) { Italic = true, Muted = true, Align = Align.Right },
            TypographyKind.Superscription => new Setting(BodySize) { Italic = true },
            TypographyKind.SectionHeading => new Setting(20, 28) { Bold = true, Italic = true, Above = 22, Below = 5 },
            TypographyKind.CrossReference => new Setting(14.25) { Italic = true, Muted = true, Below = 7 },
            TypographyKind.BookDivision or TypographyKind.AcrosticHeading
                => new Setting(15.2) { Muted = true, LetterSpacing = 2, Above = 8, Below = 8 },
            TypographyKind.BookTitle => new Setting(36, 43) { Bold = true, Align = Align.Centre, Above = 56, Below = 28 },
            TypographyKind.IntroHeading => new Setting(20) { Bold = true, Below = 12 },
            TypographyKind.IntroText => new Setting(17.1, 26.5) { Below = 12 },
            TypographyKind.IntroBullet => new Setting(17.1, 26.5) { First = 7, Rest = 22, Below = 3 },
            TypographyKind.IntroDivider => new Setting(BodySize) { Above = 32, Below = 8 },
            _ => new Setting(BodySize)
        };
    }

    /// <param name="textWidth">Width of the text column, without the footnote gutter.</param>
    public static ParagraphLayout Layout(BibleParagraph paragraph, double textWidth, ReadingTextStyle style)
    {
        var scale = style.Size / BodySize;
        var setting = SettingFor(paragraph).Scaled(scale, style.LineHeight / (LineHeight * scale));
        var top = setting.Above + (paragraph.StanzaBreakBefore ? StanzaGap * scale : 0);
        var lines = new List<PlacedLine>();
        var rules = new List<Rect>();
        PlacedLine? number = null;
        double bottom;

        if (paragraph.Kind == TypographyKind.IntroDivider)
        {
            rules.Add(new Rect(0, top, textWidth, 1));
            bottom = top + 1;
        }
        else
        {
            var source = new Source(paragraph, setting, style);
            if (paragraph.ChapterDropCap is { } chapter)
            {
                // The number is as tall as the two lines it stands beside, whatever their spacing.
                var numberScale = (style.LineHeight + CapHeight * style.Size) / (LineHeight + CapHeight * BodySize);
                top += NumberAbove * scale;
                number = NumberLine(chapter, style, numberScale, top);
                bottom = top + NumberLineHeight * numberScale;
                var beside = number.Line.Width + NumberGap * scale;
                var fitsBeside = textWidth - beside >= MinLineEms * setting.Size;

                if (fitsBeside && paragraph.Kind == TypographyKind.Superscription)
                {
                    // Whichever of the two ends higher moves down until their last baselines meet.
                    var textBottom = AddLines(lines, source, setting, textWidth, top, beside, int.MaxValue);
                    var drop = lines.Count == 0 ? 0 : Baseline(lines[^1]) - Baseline(number);
                    if (drop > 0)
                    {
                        number = Lower(number, drop);
                    }
                    else
                    {
                        for (var i = 0; i < lines.Count; i++)
                        {
                            lines[i] = Lower(lines[i], -drop);
                        }
                    }

                    bottom = Math.Max(bottom + Math.Max(drop, 0), textBottom + Math.Max(-drop, 0));
                }
                else if (fitsBeside && paragraph.Kind is TypographyKind.Prose or TypographyKind.None)
                {
                    // A drop cap stands on the last line beside it, whether or not the text gets that far.
                    bottom = Math.Max(bottom, AddLines(lines, source, setting, textWidth, top, beside, DropCapLines));
                    if (lines.Count > 0)
                    {
                        var baseline = Baseline(lines[0]) + (DropCapLines - 1) * setting.LineHeight;
                        number = Lower(number, baseline - Baseline(number));
                    }
                }
                else
                {
                    bottom = AddLines(lines, source, setting, textWidth, bottom + NumberBelow * scale, 0, 0);
                }
            }
            else
            {
                bottom = AddLines(lines, source, setting, textWidth, top, 0, 0);
            }

            if (paragraph.Kind == TypographyKind.BookTitle)
            {
                var rule = new Rect((textWidth - 36 * scale) / 2, bottom + 16 * scale, 36 * scale, 3 * scale);
                rules.Add(rule);
                bottom = rule.Bottom;
            }
        }

        bottom = Math.Max(bottom, top + paragraph.Footnotes.Count * FootnotePitch);
        return new ParagraphLayout(lines, number, rules, LinksIn(paragraph, lines), bottom + setting.Below, bottom);
    }

    private static double Baseline(PlacedLine line) => line.Origin.Y + line.Line.Baseline;

    private static PlacedLine Lower(PlacedLine line, double by) =>
        line with { Origin = line.Origin.WithY(line.Origin.Y + by) };

    private static PlacedLine NumberLine(int chapter, ReadingTextStyle style, double scale, double y)
    {
        var properties = new GenericTextRunProperties(new Typeface(style.Font), NumberSize * scale,
            foregroundBrush: style.Light);
        var line = Format(new Source(chapter.ToString(), properties), 0, double.PositiveInfinity,
            new GenericTextParagraphProperties(properties, lineHeight: NumberLineHeight * scale), null)!;
        return new PlacedLine(line, new Point(0, y - Overhang(properties, NumberLineHeight * scale)));
    }

    /// <summary>
    /// How far a line's top must sit above its slot when the font is taller than the line height. Avalonia centres
    /// letters in a line that is taller than the font, but lets them hang out of the bottom of one that is shorter.
    /// </summary>
    private static double Overhang(TextRunProperties properties, double lineHeight)
    {
        if (!FontManager.Current.TryGetGlyphTypeface(properties.Typeface, out var face))
        {
            return 0;
        }

        var metrics = face.Metrics;
        var height = (double)metrics.LineSpacing / metrics.DesignEmHeight * properties.FontRenderingEmSize;
        return Math.Max(0, (height - lineHeight) / 2);
    }

    /// <summary>Breaks the text into lines from <paramref name="y"/> down and returns where they end.</summary>
    /// <param name="shift">Extra indent of the first <paramref name="shiftedLines"/> lines, to clear a chapter number.</param>
    private static double AddLines(List<PlacedLine> lines, Source source, Setting setting, double textWidth, double y,
        double shift, int shiftedLines)
    {
        var properties = new GenericTextParagraphProperties(source.Default, textWrapping: TextWrapping.Wrap,
            lineHeight: setting.LineHeight, letterSpacing: setting.LetterSpacing);
        var overhang = Overhang(source.Default, setting.LineHeight);
        TextLine? line = null;

        for (var index = 0; index < source.Length; index += line.Length)
        {
            var x = lines.Count < shiftedLines
                ? shift
                : Math.Clamp(lines.Count == 0 ? setting.First : setting.Rest, 0,
                    Math.Max(0, textWidth - MinLineEms * setting.Size));
            var width = Math.Max(0, textWidth - x);

            line = Format(source, index, width, properties, line?.TextLineBreak);
            if (line is null || line.Length <= 0)
            {
                break;
            }

            x += setting.Align switch
            {
                Align.Centre => (width - line.Width) / 2,
                Align.Right => width - line.Width,
                _ => 0
            };
            lines.Add(new PlacedLine(line, new Point(x, y - overhang)));
            y += setting.LineHeight;
        }

        return y;
    }

    // Alignment is worked out by the caller, so every line is formatted flush left.
    private static TextLine? Format(ITextSource source, int index, double width, TextParagraphProperties properties,
        TextLineBreak? previous) => TextFormatter.Current.FormatLine(source, index, width, properties, previous);

    private static IReadOnlyList<LinkArea> LinksIn(BibleParagraph paragraph, List<PlacedLine> lines)
    {
        if (paragraph.Kind != TypographyKind.CrossReference)
        {
            return [];
        }

        var links = new List<LinkArea>();
        foreach (var (start, reference) in ReferencesIn(paragraph.Text))
        {
            var end = start + reference.Display.Length;
            foreach (var (line, origin) in lines)
            {
                var from = Math.Max(start, line.FirstTextSourceIndex);
                var to = Math.Min(end, line.FirstTextSourceIndex + line.Length);
                if (from >= to)
                {
                    continue;
                }

                var bounds = line.GetTextBounds(from, to - from);
                if (bounds.Count > 0)
                {
                    var left = bounds.Min(b => b.Rectangle.Left);
                    var right = bounds.Max(b => b.Rectangle.Right);
                    links.Add(new LinkArea(new Rect(origin.X + left, origin.Y, right - left, line.Height), reference));
                }
            }
        }

        return links;
    }

    private static IEnumerable<(int Start, ReferenceSegment Reference)> ReferencesIn(string text)
    {
        // The reference parser knows only plain spaces. Swapping them in keeps every position.
        text = text.Replace('\u00A0', ' ').Replace(NarrowNoBreakSpace, ' ');
        var from = 0;
        foreach (var reference in CrossReferenceParser.Parse(text).OfType<ReferenceSegment>())
        {
            var start = text.IndexOf(reference.Display, from, StringComparison.Ordinal);
            if (start < 0)
            {
                continue;
            }

            yield return (start, reference);
            from = start + reference.Display.Length;
        }
    }

    // A verse number is superscript digits (perhaps a range or a letter with them) up to its narrow no-break space.
    [GeneratedRegex(@"[⁰¹²³⁴-⁹]\S*\u202F")]
    private static partial Regex VerseNumber();

    /// <summary>
    /// The text to show, cut into runs that look alike. Positions match the paragraph's text, except that a bullet is
    /// put in front of an introduction's list entry.
    /// </summary>
    private sealed class Source : ITextSource
    {
        private readonly List<Run> _runs = [];

        public Source(string text, TextRunProperties properties)
        {
            Default = properties;
            Length = text.Length;
            _runs.Add(new Run(0, text.AsMemory(), properties));
        }

        public Source(BibleParagraph paragraph, Setting setting, ReadingTextStyle style)
        {
            var text = paragraph.Kind == TypographyKind.IntroBullet ? "•\u00A0\u00A0" + paragraph.Text : paragraph.Text;
            var typeface = new Typeface(style.Font, setting.Italic ? FontStyle.Italic : FontStyle.Normal,
                setting.Bold ? FontWeight.Bold : FontWeight.Normal);
            var brush = setting.Muted ? style.Muted : style.Text;
            Default = new GenericTextRunProperties(typeface, setting.Size, foregroundBrush: brush);
            Length = text.Length;

            var special = new List<Run>();
            if (paragraph.Kind == TypographyKind.CrossReference)
            {
                // A reference line has no verse numbers, so an ordinary no-break space does: every font has it.
                text = text.Replace(NarrowNoBreakSpace, '\u00A0');
                var linked = new GenericTextRunProperties(typeface, setting.Size, TextDecorations.Underline, brush);
                special.AddRange(ReferencesIn(text)
                    .Select(x => new Run(x.Start, text.AsMemory(x.Start, x.Reference.Display.Length), linked)));
            }
            else
            {
                AddVerseNumbers(special, text, typeface, setting, style);
                AddNarrowSpaces(special, text, typeface, setting);
                AddSmallCapitals(special, text, typeface, setting, brush);
                special.Sort((a, b) => a.Start.CompareTo(b.Start));
            }

            var end = 0;
            foreach (var run in special)
            {
                AddPlain(text, end, run.Start);
                _runs.Add(run);
                end = run.End;
            }

            AddPlain(text, end, text.Length);
        }

        public TextRunProperties Default { get; }

        public int Length { get; }

        public TextRun GetTextRun(int textSourceIndex)
        {
            foreach (var run in _runs)
            {
                if (textSourceIndex < run.End)
                {
                    return new TextCharacters(run.Text[(textSourceIndex - run.Start)..], run.Properties);
                }
            }

            return new TextEndOfParagraph();
        }

        private void AddPlain(string text, int start, int end)
        {
            if (end > start)
            {
                _runs.Add(new Run(start, text.AsMemory(start, end - start), Default));
            }
        }

        // Always upright: verse numbers normally are, and not every italic face has superscript digits.
        private static void AddVerseNumbers(List<Run> special, string text, Typeface typeface, Setting setting,
            ReadingTextStyle style)
        {
            TextRunProperties? properties = null;
            foreach (var match in VerseNumber().EnumerateMatches(text))
            {
                properties ??= new GenericTextRunProperties(new Typeface(typeface.FontFamily, FontStyle.Normal, typeface.Weight),
                    setting.Size, foregroundBrush: style.Muted);
                special.Add(new Run(match.Index, text.AsMemory(match.Index, match.Length - 1), properties));
            }
        }

        // Not every reading font has the narrow no-break space, and one from another font would move the line. An
        // ordinary no-break space, which they all have, is drawn as small as it takes to be as wide.
        private static void AddNarrowSpaces(List<Run> special, string text, Typeface typeface, Setting setting)
        {
            TextRunProperties? properties = null;
            for (var i = text.IndexOf(NarrowNoBreakSpace); i >= 0; i = text.IndexOf(NarrowNoBreakSpace, i + 1))
            {
                properties ??= new GenericTextRunProperties(typeface, setting.Size * NarrowSpaceScale(typeface));
                special.Add(new Run(i, "\u00A0".AsMemory(), properties));
            }
        }

        private static double NarrowSpaceScale(Typeface typeface) =>
            FontManager.Current.TryGetGlyphTypeface(typeface, out var face)
            && face.CharacterToGlyphMap.TryGetGlyph('\u00A0', out var glyph)
            && face.TryGetHorizontalGlyphAdvance(glyph, out var advance) && advance > 0
                ? NarrowSpaceWidth * face.Metrics.DesignEmHeight / advance
                : 0.5;

        // The font's own small capitals replace lowercase letters. Without them, capitals are drawn smaller.
        private static void AddSmallCapitals(List<Run> special, string text, Typeface typeface, Setting setting, IBrush brush)
        {
            var ranges = SmallCaps.Find(text);
            if (ranges.Count == 0)
            {
                return;
            }

            var hasFeature = FontManager.Current.TryGetGlyphTypeface(typeface, out var face)
                && face.SupportedFeatures.Contains(SmallCapsTag);
            var properties = hasFeature
                ? new GenericTextRunProperties(typeface, setting.Size, foregroundBrush: brush, fontFeatures: SmallCapsFeature)
                : new GenericTextRunProperties(typeface, setting.Size * 0.75, foregroundBrush: brush);

            foreach (var (start, length) in ranges)
            {
                // The feature run needs a string of its own: Avalonia shapes neighbouring runs of one string together
                // when only their font features differ, and then the feature is lost.
                special.Add(new Run(start, hasFeature
                    ? text.Substring(start, length).ToLowerInvariant().AsMemory()
                    : text.AsMemory(start, length), properties));
            }
        }

        private readonly record struct Run(int Start, ReadOnlyMemory<char> Text, TextRunProperties Properties)
        {
            public int End => Start + Text.Length;
        }
    }
}
