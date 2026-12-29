using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using MyBibleApp.Models;
using MyBibleApp.Typography;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>Where each kind of paragraph puts its lines (layout engine v5). All values are in dip, from the text column's corner.</summary>
public class ParagraphLayouterTests
{
    private const string Long =
        "The keeper of the lamp walked slowly down to the harbour and counted the boats, and when the last of them had " +
        "come in from the evening water he turned back up the hill, singing quietly to himself until the door was shut.";

    private static ReadingTextStyle Style(ReadingFont? font = null) =>
        new((font ?? ReadingFont.Default).Family, Brushes.Black, Brushes.Gray, Brushes.Silver, Brushes.Gainsboro);

    private static ParagraphLayout L(BibleParagraph paragraph, double width, ReadingFont? font = null) =>
        ParagraphLayouter.Layout(paragraph, width, Style(font));

    private static BibleParagraph P(TypographyKind kind, string text, int? chapter = null, int indent = 0,
        bool stanzaBreak = false, int footnotes = 0) =>
        new(text, chapter, chapter ?? 1, 1,
            Enumerable.Range(1, footnotes).Select(i => new BibleFootnote(i.ToString(), "A note.")).ToList())
        {
            Kind = kind,
            IndentLevel = indent,
            StanzaBreakBefore = stanzaBreak
        };

    private static double BaselineOf(PlacedLine line) => line.Origin.Y + line.Line.Baseline;

    private static double Right(PlacedLine line) => line.Origin.X + line.Line.Width;

    private static IEnumerable<(string Text, TextRunProperties Properties)> Runs(ParagraphLayout layout) =>
        from line in layout.Lines
        from run in line.Line.TextRuns
        where run.Properties is not null && run.Length > 0
        select (run.Text.ToString(), run.Properties!);

    private static Task Ui(Action body) => HeadlessSession.RunAsync(() =>
    {
        body();
        return Task.CompletedTask;
    });

    [Fact]
    public Task Drop_Cap_Wraps_Two_Lines() => Ui(() =>
    {
        var l = L(P(TypographyKind.Prose, Long, chapter: 8), 400);

        Assert.Equal(0, l.ChapterNumber!.Origin.X);
        Assert.Equal(BaselineOf(l.Lines[1]), BaselineOf(l.ChapterNumber), 0.01); // it stands on the second line
        Assert.Equal(l.ChapterNumber.Line.Width + 13, l.Lines[0].Origin.X, 0.01);
        Assert.True(l.Lines[0].Origin.X > 20 && l.Lines[1].Origin.X == l.Lines[0].Origin.X);
        Assert.Equal(0, l.Lines[2].Origin.X);
        Assert.Equal(32, l.Lines[0].Origin.Y);
        Assert.All(l.Lines, line => Assert.True(Right(line) <= 400.5));
        Assert.True(l.Lines[2].Origin.Y >= 32 + 57);
        Assert.Equal(32 + l.Lines.Count * 30, l.Height, 0.01);
    });

    [Fact]
    public Task Lines_Hold_The_Whole_Text_In_Order_And_Are_30_Apart() => Ui(() =>
    {
        var l = L(P(TypographyKind.Prose, Long), 300);

        Assert.Null(l.ChapterNumber);
        Assert.Equal(Long, string.Concat(Runs(l).Select(r => r.Text)));
        Assert.Equal(Enumerable.Range(0, l.Lines.Count).Select(i => i * 30.0), l.Lines.Select(x => x.Origin.Y));
        Assert.Equal(l.Lines.Count * 30, l.Height, 0.01);
    });

    [Fact]
    public Task Wrapped_Poetry_Hangs() => Ui(() =>
    {
        var q = L(P(TypographyKind.Poetry, Long, indent: 2), 300);

        Assert.Equal(38, q.Lines[0].Origin.X);
        Assert.True(q.Lines.Count > 2);
        Assert.All(q.Lines.Skip(1), line => Assert.Equal(76, line.Origin.X));
        Assert.All(q.Lines, line => Assert.True(Right(line) <= 300.5));
    });

    [Fact]
    public Task List_Lines_All_Share_The_Indent() => Ui(() =>
    {
        var l = L(P(TypographyKind.ListItem, Long, indent: 2), 300);

        Assert.True(l.Lines.Count > 2);
        Assert.All(l.Lines, line => Assert.Equal(38, line.Origin.X));
    });

    [Fact]
    public Task A_Stanza_Break_Adds_12_Above() => Ui(() =>
    {
        var l = L(P(TypographyKind.Poetry, "Sing.", indent: 1, stanzaBreak: true), 400);

        Assert.Equal(12, l.Lines[0].Origin.Y);
        Assert.Equal(42, l.Height, 0.01);
    });

    [Fact]
    public Task Selah_Is_Right_Aligned_Italic_And_Muted() => Ui(() =>
    {
        var l = L(P(TypographyKind.Selah, "Selah"), 400);

        Assert.Equal(400, Right(l.Lines.Single()), 0.01);
        var run = Runs(l).Single();
        Assert.Equal(FontStyle.Italic, run.Properties.Typeface.Style);
        Assert.Same(Brushes.Gray, run.Properties.ForegroundBrush);
    });

    [Theory]
    [InlineData(300)] // several lines: the text is taller than the number
    [InlineData(3000)] // one line
    public Task Superscription_Shares_The_Numbers_Last_Baseline(double width) => Ui(() =>
    {
        var d = L(P(TypographyKind.Superscription, Long, chapter: 51), width);
        var last = d.Lines[^1];

        Assert.Equal(BaselineOf(d.ChapterNumber!), BaselineOf(last), 0.5);
        Assert.Equal(0, d.ChapterNumber!.Origin.X);
        Assert.All(d.Lines, line => Assert.Equal(d.ChapterNumber.Line.Width + 13, line.Origin.X, 0.01));
        Assert.All(d.Lines, line => Assert.True(Right(line) <= width + 0.5));
        // The taller of the two starts 32 down, and the paragraph ends below both.
        if (d.Lines.Count > 2) Assert.Equal(32, d.Lines[0].Origin.Y, 0.01);
        else Assert.InRange(BaselineOf(d.ChapterNumber), 32 + 45, 32 + 55);
        Assert.InRange(d.Height, last.Origin.Y + 30, last.Origin.Y + 38);
    });

    [Theory]
    [InlineData(TypographyKind.Poetry)]
    [InlineData(TypographyKind.Selah)]
    [InlineData(TypographyKind.ListItem)]
    public Task Poetry_And_List_Openings_Start_Below_The_Number(TypographyKind kind) => Ui(() =>
    {
        var o = L(P(kind, "Sing.", indent: 1, chapter: 3), 400);

        Assert.True(o.Lines[0].Origin.Y >= o.ChapterNumber!.Origin.Y + o.ChapterNumber.Line.Height);
        Assert.Equal(0, o.ChapterNumber.Origin.X);
        Assert.InRange(BaselineOf(o.ChapterNumber), 32 + 45, 32 + 55); // the digits stand inside their 57 line
        Assert.Equal(32 + 57 + 4, o.Lines[0].Origin.Y, 0.01);
        Assert.Equal(32 + 57 + 4 + 30, o.Height, 0.01);
    });

    [Fact]
    public Task One_Line_Prose_Opening_Reserves_The_Drop_Cap() => Ui(() =>
    {
        foreach (var font in ReadingFont.All)
        {
            var l = L(P(TypographyKind.Prose, "Short.", chapter: 2), 400, font);

            Assert.True(l.Height >= 32 + 57);
            Assert.True(BaselineOf(l.ChapterNumber!) <= l.Height, $"{font.Label}: the number reaches into the next paragraph");
        }
    });

    [Fact]
    public Task Words_Are_Never_Broken_Where_Their_Look_Changes() => Ui(() =>
    {
        const string text = "He told the LORD. ²²\u202FThen the GOD of old, “LORD’s” own, sang (LORD) ³\u202Fagain.";
        foreach (var font in ReadingFont.All)
        for (var width = 110; width < 290; width += 3) // the longest word fits in every one
        {
            foreach (var (line, _) in L(P(TypographyKind.Prose, text), width, font).Lines)
            {
                if (line.FirstTextSourceIndex == 0) continue;
                Assert.True(text[line.FirstTextSourceIndex - 1] == ' ',
                    $"{font.Label} at {width}: broke before '{text[line.FirstTextSourceIndex..]}'");
            }
        }
    });

    [Fact]
    public Task Narrow_Width_Long_Word_And_Three_Digit_Chapter() => Ui(() =>
    {
        var n = L(P(TypographyKind.Prose, new string('m', 200), chapter: 119), 120);

        Assert.All(n.Lines, line => Assert.True(line.Origin.X + line.Line.Width <= 121));
        Assert.Equal(200, Runs(n).Sum(r => r.Text.Length)); // nothing lost
    });

    [Theory]
    [InlineData(TypographyKind.Prose)]
    [InlineData(TypographyKind.Superscription)]
    public Task The_Number_Takes_Its_Own_Line_When_Under_57_Is_Left_Beside_It(TypographyKind kind) => Ui(() =>
    {
        var number = L(P(kind, "Short.", chapter: 119), 400).ChapterNumber!.Line.Width;

        var beside = L(P(kind, "Short.", chapter: 119), number + 13 + 57.5);
        Assert.Equal(number + 13, beside.Lines[0].Origin.X, 0.01);

        var below = L(P(kind, "Short.", chapter: 119), number + 13 + 56.5);
        Assert.All(below.Lines, line => Assert.Equal(0, line.Origin.X));
        Assert.Equal(32 + 57 + 4, below.Lines[0].Origin.Y, 0.01);
    });

    [Theory]
    [InlineData(TypographyKind.Poetry, 120)]
    [InlineData(TypographyKind.ListItem, 90)]
    [InlineData(TypographyKind.IntroBullet, 60)]
    [InlineData(TypographyKind.Poetry, 30)]
    public Task Deep_Indents_Give_Way_In_A_Narrow_Column(TypographyKind kind, double width) => Ui(() =>
    {
        var l = L(P(kind, new string('m', 60), indent: 4), width);

        Assert.All(l.Lines, line => Assert.True(Right(line) <= width + 1));
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task No_Width_To_Speak_Of_Still_Ends(double width) => Ui(() =>
    {
        foreach (var kind in Enum.GetValues<TypographyKind>())
        {
            var l = L(P(kind, "Sing now.", chapter: 119, indent: 4), width);
            Assert.True(double.IsFinite(l.Height) && l.Height > 0);
        }
    });

    [Fact]
    public Task Footnotes_Set_The_Minimum_Height() => Ui(() =>
    {
        Assert.Equal(96, L(P(TypographyKind.Prose, "Short.", footnotes: 4), 400).Height, 0.01);
        Assert.Equal(30, L(P(TypographyKind.Prose, "Short.", footnotes: 1), 400).Height, 0.01);
        // The margins come on top of the footnotes.
        Assert.Equal(22 + 96 + 5, L(P(TypographyKind.SectionHeading, "Short", footnotes: 4), 400).Height, 0.01);
    });

    [Fact]
    public void Small_Caps_Ranges()
    {
        Assert.Equal(new[] { (1, 3), (10, 2) }, SmallCaps.Find("LORD our GOD, not LORDLY"));
        Assert.Equal(new[] { (3, 3) }, SmallCaps.Find("²\u202FLORD’s"));
        Assert.Empty(SmallCaps.Find("The Lord God, OVERLORD, GODLY"));
    }

    [Fact]
    public Task Small_Capitals_Look_Smaller_In_Every_Font_And_Keep_Their_Place() => Ui(() =>
    {
        foreach (var font in ReadingFont.All)
        foreach (var kind in new[] { TypographyKind.Prose, TypographyKind.Superscription, TypographyKind.SectionHeading })
        {
            var paragraph = P(kind, "the LORD said");
            var l = L(paragraph, 400, font);

            Assert.Equal("the LORD said", paragraph.Text);
            Assert.Equal(13, Runs(l).Sum(r => r.Text.Length));

            var run = Runs(l).Single(r => r.Text.Equals("ORD", StringComparison.OrdinalIgnoreCase));
            var usesFeature = run.Properties.FontFeatures?.Any(f => f.Tag == "smcp") == true;
            var size = kind == TypographyKind.SectionHeading ? 20 : 19;
            Assert.Equal(usesFeature ? "ord" : "ORD", run.Text);
            Assert.Equal(usesFeature ? size : size * 0.75, run.Properties.FontRenderingEmSize, 0.001);

            // The letters are neither full capitals nor plain lowercase, so the feature really was applied.
            var drawn = l.Lines[0].Line.TextRuns.OfType<ShapedTextRun>().Single(r => r.Text.ToString() == run.Text).Size.Width;
            double Plain(string text) => new TextLayout(text, run.Properties.Typeface, size, Brushes.Black).Width;
            Assert.True(drawn < Plain("ORD") - 1, $"{font.Label} {kind}: {drawn} is as wide as capitals");
            Assert.True(Math.Abs(drawn - Plain("ord")) > 0.1, $"{font.Label} {kind}: {drawn} is plain lowercase");
        }
    });

    [Fact]
    public Task Verse_Numbers_Are_Muted_And_Upright_Even_In_Italic_Text() => Ui(() =>
    {
        foreach (var font in ReadingFont.All)
        foreach (var kind in new[] { TypographyKind.Prose, TypographyKind.Superscription, TypographyKind.Selah })
        {
            var runs = Runs(L(P(kind, "Of a singer. ¹²\u202FHear me. ¹³-¹⁴\u202FSing."), 400, font)).ToList();

            foreach (var number in runs.Where(r => r.Text.Any(c => "¹²³⁴".Contains(c))))
            {
                Assert.Equal(FontStyle.Normal, number.Properties.Typeface.Style);
                Assert.Same(Brushes.Gray, number.Properties.ForegroundBrush);
                Assert.Equal(19, number.Properties.FontRenderingEmSize);
            }

            Assert.Contains(runs, r => r.Text.StartsWith("¹²"));
            var words = runs.Single(r => r.Text.Contains("Hear me."));
            Assert.Equal(kind == TypographyKind.Prose ? FontStyle.Normal : FontStyle.Italic, words.Properties.Typeface.Style);
            Assert.Same(kind == TypographyKind.Selah ? Brushes.Gray : Brushes.Black, words.Properties.ForegroundBrush);
        }
    });

    public static TheoryData<string> FontIds => new(ReadingFont.All.Select(f => f.Id));

    // Not every font has the narrow no-break space of the text. A stand-in font for it would move the line.
    [Theory]
    [MemberData(nameof(FontIds))]
    public Task Numbered_Lines_Use_Only_The_Reading_Font_And_Keep_The_Baseline(string fontId) => Ui(() =>
    {
        var font = ReadingFont.GetById(fontId);
        foreach (var kind in new[] { TypographyKind.Prose, TypographyKind.Superscription, TypographyKind.SectionHeading })
        {
            var plain = L(P(kind, "Hear me."), 400, font).Lines.Single();
            var numbered = L(P(kind, "¹²\u202FHear me. ¹³-¹⁴\u202FSing."), 400, font).Lines.Single();

            Assert.Equal(BaselineOf(plain), BaselineOf(numbered), 0.01);
            Assert.Equal(plain.Line.Height, numbered.Line.Height, 0.01);

            var own = new[] { FontStyle.Normal, FontStyle.Italic }.SelectMany(style =>
                    new[] { FontWeight.Normal, FontWeight.Bold }.Select(weight => new Typeface(font.Family, style, weight)))
                .Select(t => FontManager.Current.TryGetGlyphTypeface(t, out var face) ? face : null).ToList();
            foreach (var run in numbered.Line.TextRuns.OfType<ShapedTextRun>())
            {
                Assert.True(own.Contains(run.GlyphRun.GlyphTypeface),
                    $"{kind}: '{run.Text}' is drawn in {run.GlyphRun.GlyphTypeface.FamilyName}");
                Assert.DoesNotContain(run.GlyphRun.GlyphInfos, g => g.GlyphIndex == 0);
            }

            // The space is there, about as wide in every font, and holds one text position.
            var gap = numbered.Line.GetTextBounds(2, 1).Single().Rectangle.Width;
            Assert.Equal(0.125 * numbered.Line.TextRuns[0].Properties!.FontRenderingEmSize, gap, 0.05);
        }
    });

    [Theory] // an imported translation may join words with either no-break space
    [InlineData('\u00A0')]
    [InlineData('\u202F')]
    public Task No_Break_Spaces_Hold_Words_Together(char space) => Ui(() =>
    {
        var text = $"aaaa bbbb{space}cccc dddd";
        for (var width = 80.0; width < 200; width += 5)
        {
            var lines = L(P(TypographyKind.Prose, text), width).Lines;

            // A break is allowed only where a plain space is, unless the joined words cannot fit on a line at all.
            Assert.DoesNotContain(lines, x => width >= 110 && x.Line.FirstTextSourceIndex is > 9 and < 15);
        }
    });

    [Fact] // not every reading font has U+202F, so one from the source gets the same thin stand-in as after a number
    public Task A_Narrow_No_Break_Space_Of_The_Source_Is_Drawn_Thin() => Ui(() =>
    {
        var runs = Runs(L(P(TypographyKind.Prose, "\u201C\u202F\u2018Sing\u2019\u202F\u201D"), 400)).ToList();

        Assert.DoesNotContain(runs, r => r.Text.Contains('\u202F'));
        var spaces = runs.Where(r => r.Text == "\u00A0").ToList();
        Assert.Equal(2, spaces.Count);
        Assert.All(spaces, r => Assert.True(r.Properties.FontRenderingEmSize < ParagraphLayouter.BodySize));
    });

    [Theory] // no-break spaces in a reference line do not stop it being a link, or bring in another font
    [InlineData('\u00A0')]
    [InlineData('\u202F')]
    public Task A_Reference_With_No_Break_Spaces_Is_Still_A_Link(char space) => Ui(() =>
    {
        var layout = L(P(TypographyKind.CrossReference, $"(1{space}John{space}2:3; Luke 6:20)"), 400);

        Assert.Equal([("1jn", 2, 3), ("luk", 6, 20)],
            layout.Links.Select(x => (x.Reference.BookCode, x.Reference.Chapter, x.Reference.Verse)));
        Assert.DoesNotContain(Runs(layout), r => r.Text.Contains('\u202F'));
    });

    [Fact]
    public Task Cross_Reference_Has_Link_Areas() => Ui(() =>
    {
        const string text = "(Matthew 5:3; Luke 6:20)";
        var l = L(P(TypographyKind.CrossReference, text), 400);

        Assert.Equal(2, l.Links.Count);
        Assert.Equal(["mat", "luk"], l.Links.Select(x => x.Reference.BookCode));
        var line = l.Lines.Single();
        Assert.True(l.Links[0].Bounds.X > 0); // after the bracket
        Assert.True(l.Links[1].Bounds.X > l.Links[0].Bounds.Right);
        Assert.True(l.Links[1].Bounds.Right < Right(line));
        Assert.All(l.Links, x => Assert.Equal((0, 30), (x.Bounds.Y, x.Bounds.Height)));
        Assert.Equal(["Matthew 5:3", "Luke 6:20"],
            Runs(l).Where(r => r.Properties.TextDecorations?.Count > 0).Select(r => r.Text));
        Assert.Equal(37, l.Height, 0.01);
    });

    [Fact]
    public Task A_Reference_That_Wraps_Has_An_Area_On_Each_Line() => Ui(() =>
    {
        var l = L(P(TypographyKind.CrossReference, "(1 Thessalonians 5:3)"), 90);

        Assert.True(l.Lines.Count > 1);
        Assert.Equal(l.Lines.Count, l.Links.Count);
        Assert.All(l.Links, x => Assert.Equal("1th", x.Reference.BookCode));
        Assert.Equal(l.Lines.Select(x => x.Origin.Y), l.Links.Select(x => x.Bounds.Y));
    });

    [Fact]
    public Task Title_Has_A_Centred_Rule() => Ui(() =>
    {
        var l = L(P(TypographyKind.BookTitle, "Songs"), 400);

        var rule = l.Rules.Single();
        Assert.Equal(200, rule.Center.X);
        Assert.Equal(new Size(36, 3), rule.Size);
        Assert.Equal(56 + 43 + 16, rule.Y, 0.01);
        Assert.Equal(56 + 43 + 16 + 3 + 28, l.Height, 0.01);
        var line = l.Lines.Single();
        Assert.InRange(BaselineOf(line), 56 + 28, 56 + 38);
        Assert.Equal(200, line.Origin.X + line.Line.Width / 2, 0.01);
    });

    [Theory]
    [InlineData(TypographyKind.SectionHeading, 20, 28, 22, 5)]
    [InlineData(TypographyKind.BookDivision, 15.2, 30, 8, 8)]
    [InlineData(TypographyKind.AcrosticHeading, 15.2, 30, 8, 8)]
    [InlineData(TypographyKind.IntroHeading, 20, 30, 0, 12)]
    [InlineData(TypographyKind.IntroText, 17.1, 26.5, 0, 12)]
    [InlineData(TypographyKind.Superscription, 19, 30, 0, 0)]
    public Task Other_Kinds_Have_Their_Size_And_Margins(TypographyKind kind, double size, double lineHeight, double above,
        double below) => Ui(() =>
    {
        var l = L(P(kind, "Words"), 400);

        Assert.Equal(size, Runs(l).First().Properties.FontRenderingEmSize);
        Assert.Equal(new Point(0, above), l.Lines.Single().Origin);
        Assert.Equal(above + lineHeight + below, l.Height, 0.01);
    });

    [Fact]
    public Task Heading_Letters_Are_Spaced_Two_Apart() => Ui(() =>
    {
        var division = L(P(TypographyKind.BookDivision, "BOOK"), 400).Lines[0].Line;
        var plain = new TextLayout("BOOK", new Typeface(ReadingFont.Default.Family), 15.2, Brushes.Black);

        Assert.InRange(division.WidthIncludingTrailingWhitespace - plain.WidthIncludingTrailingWhitespace, 5.9, 8.1);
    });

    [Fact]
    public Task Intro_Bullet_Is_Drawn_And_Hangs() => Ui(() =>
    {
        var l = L(P(TypographyKind.IntroBullet, Long), 300);

        Assert.StartsWith("•", Runs(l).First().Text);
        Assert.Equal(7, l.Lines[0].Origin.X);
        Assert.All(l.Lines.Skip(1), line => Assert.Equal(22, line.Origin.X));
        Assert.Equal(l.Lines.Count * 26.5 + 3, l.Height, 0.01);
    });

    [Fact]
    public Task Intro_Divider_Is_A_Full_Width_Rule() => Ui(() =>
    {
        var l = L(P(TypographyKind.IntroDivider, ""), 400);

        Assert.Empty(l.Lines);
        Assert.Equal(new Rect(0, 32, 400, 1), l.Rules.Single());
        Assert.Equal(41, l.Height, 0.01);
    });
}
