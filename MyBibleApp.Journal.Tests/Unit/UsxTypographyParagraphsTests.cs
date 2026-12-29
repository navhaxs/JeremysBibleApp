using System.Linq;
using System.Xml.Linq;
using MyBibleApp.Models;
using MyBibleApp.Services;
using Xunit;

namespace MyBibleApp.Journal.Tests.Unit;

public class UsxTypographyParagraphsTests
{
    private const string Songs = """
        <usx version="3.0"><book code="PSA" style="id">Test</book><para style="mt1">Songs</para>
        <chapter number="1" style="c"/>
        <para style="ms">BOOK I</para><para style="d">Songs 1–41</para><para style="s1">Two roads</para>
        <para style="r">(<ref loc="MAT 5:3">Matthew 5:3</ref>)</para>
        <para style="d"><verse number="1" style="v"/>Of a singer.<note caller="+" style="f"><char style="ft">A note.</char></note></para>
        <para style="b"/>
        <para style="q1">To you I sing.<verse number="2" style="v"/>Hear me,</para>
        <para style="q2">the LORD who hears.</para>
        <para style="qr">Selah</para></usx>
        """;

    private static BibleBook Parse(string xml, LoadOptions options = LoadOptions.None) =>
        new UsxBibleParser().Parse(XDocument.Parse(xml, options));

    [Fact]
    public void Kinds_Text_And_Chapter_Number()
    {
        var p = Parse(Songs).TypographyParagraphs;

        Assert.Equal(new[] { TypographyKind.BookTitle, TypographyKind.BookDivision, TypographyKind.SectionHeading,
            TypographyKind.CrossReference, TypographyKind.Superscription, TypographyKind.Poetry, TypographyKind.Poetry,
            TypographyKind.Selah }, p.Select(x => x.Kind));                  // the chapter range line is gone
        Assert.Equal("Of a singer.", p[4].Text);                             // no verse 1, no footnote marker
        Assert.Single(p[4].Footnotes);
        Assert.Equal("To you I sing. ²\u202FHear me,", p[5].Text);
        Assert.Equal(new int?[] { null, null, null, null, 1, null, null, null }, p.Select(x => x.ChapterDropCap));
        Assert.Equal(new[] { false, false, false, false, false, true, false, false }, p.Select(x => x.StanzaBreakBefore));
        Assert.Equal(new[] { 1, 2 }, new[] { p[5].IndentLevel, p[6].IndentLevel });
        Assert.Equal(new[] { 2, 2 }, new[] { p[5].StartVerse, p[6].StartVerse }); // same rules as the old list
    }

    [Fact]
    public void Introduction_Has_Kinds_A_Divider_And_No_Copyright()
    {
        var p = Parse(UsxBibleParserIntroTests.WithIntro).TypographyParagraphs;

        Assert.Equal(new[] { "Jonah", "Introduction", "First intro paragraph.", "A list entry.", "A plain entry.", "",
            "Opening words.", "[A note inside the chapter.]" }, p.Select(x => x.Text));
        Assert.Equal(new[] { TypographyKind.BookTitle, TypographyKind.IntroHeading, TypographyKind.IntroText,
            TypographyKind.IntroBullet, TypographyKind.IntroBullet, TypographyKind.IntroDivider, TypographyKind.Prose,
            TypographyKind.Prose }, p.Select(x => x.Kind));
        Assert.Equal(1, p.Single(x => x.ChapterDropCap == 1).StartVerse);
    }

    [Fact]
    public void Styles_Map_To_Kinds_Indents_And_Reader_Flags()
    {
        var p = Parse("""
            <usx version="3.0"><book code="PSA" style="id">Test</book><para style="h">Header</para>
            <chapter number="1" style="c"/>
            <para style="mr">A range</para><para style="s2">A smaller heading</para><para style="qa">ALEPH</para>
            <para style="li1"><verse number="1" style="v"/>one</para><para style="li2">two</para>
            <para style="lf">after the list</para><para style="pi1">quoted</para><para style="q">bare</para>
            <para style="q3">deep</para><para style="qc">centred</para><para style="qr">Selah</para>
            <para style="pc">anything else</para><para style="r">(Matthew 5:3)</para>
            <chapter number="2" style="c"/>
            <para style="p"><verse number="1" style="v"/>Again.</para></usx>
            """).TypographyParagraphs;

        Assert.Equal("Header", p[0].Text); // no main title, so the running header names the book
        Assert.Equal(new[]
        {
            (TypographyKind.BookTitle, 0), (TypographyKind.SectionHeading, 0), (TypographyKind.SectionHeading, 0),
            (TypographyKind.AcrosticHeading, 0), (TypographyKind.ListItem, 1), (TypographyKind.ListItem, 2),
            (TypographyKind.ListItem, 1), (TypographyKind.ListItem, 1), (TypographyKind.Poetry, 1),
            (TypographyKind.Poetry, 3), (TypographyKind.Poetry, 1), (TypographyKind.Selah, 0),
            (TypographyKind.Prose, 0), (TypographyKind.CrossReference, 0), (TypographyKind.Prose, 0)
        }, p.Select(x => (x.Kind, x.IndentLevel)));
        Assert.Equal(new[] { "A range", "A smaller heading", "ALEPH" },
            p.Skip(1).Where(x => x.IsHeading).Select(x => x.Text));
        Assert.True(p[0].IsHeading);
        Assert.Equal("(Matthew 5:3)", p.Single(x => x.IsParallelReference).Text);
        Assert.Equal(new[] { 1, 3, 1, 2 }, p.Where(x => x.IsPoetry).Select(x => x.PoetryIndentLevel));
        Assert.Equal(new[] { "one", "Again." }, p.Where(x => x.HasChapterDropCap).Select(x => x.Text));
        Assert.Equal((2, 1), (p[^1].StartChapter, p[^1].StartVerse));
    }

    [Theory]
    [InlineData("ms")]
    [InlineData("ms1")]
    [InlineData("ms2")]
    public void Book_Division_Drops_The_Chapter_Range_Under_It(string style)
    {
        var p = Parse($"""
            <usx version="3.0"><book code="PSA" style="id">Test</book><chapter number="1" style="c"/>
            <para style="{style}">BOOK I</para><para style="d">Songs 1–41</para>
            <para style="p"><verse number="1" style="v"/>Words.</para></usx>
            """).TypographyParagraphs;

        Assert.Equal(new[] { "Test", "BOOK I", "Words." }, p.Select(x => x.Text));
        Assert.Equal(TypographyKind.BookDivision, p[1].Kind);
        Assert.True(p[1].IsHeading);
        Assert.Equal(1, p[2].ChapterDropCap);
    }

    [Fact] // the division closes the chapter before, so what opens the next one is not its range line
    public void Superscription_In_The_Chapter_After_A_Book_Division_Is_Kept()
    {
        var p = Parse("""
            <usx version="3.0"><book code="PSA" style="id">Test</book><chapter number="1" style="c"/>
            <para style="ms">BOOK II</para><chapter number="2" style="c"/>
            <para style="d">A song for 2 choirs.</para></usx>
            """).TypographyParagraphs;

        Assert.Equal(TypographyKind.Superscription, p[^1].Kind);
        Assert.Equal("A song for 2 choirs.", p[^1].Text);
        Assert.Equal(2, p[^1].ChapterDropCap);
    }

    [Theory] // a range line has no verse in it and does have numbers
    [InlineData("<verse number=\"1\" style=\"v\"/>A song for 2 choirs.", "A song for 2 choirs.")]
    [InlineData("Of a singer.", "Of a singer.")]
    public void Superscription_Right_After_A_Book_Division_Is_Kept(string content, string text)
    {
        var p = Parse($"""
            <usx version="3.0"><book code="PSA" style="id">Test</book><chapter number="1" style="c"/>
            <para style="ms">BOOK I</para><para style="d">{content}</para></usx>
            """).TypographyParagraphs;

        Assert.Equal(TypographyKind.Superscription, p[^1].Kind);
        Assert.Equal(text, p[^1].Text);
        Assert.Equal(1, p[^1].ChapterDropCap);
    }

    // Imported translations use styles that the bundled text does not.
    [Fact]
    public void File_Metadata_Is_Not_Shown_And_Makes_No_Introduction()
    {
        var p = Parse("""
            <usx version="3.0"><book code="GEN" style="id">Test</book>
            <para style="ide">UTF-8</para><para style="sts">1</para><para style="usfm">3.0</para>
            <para style="h">Header</para><para style="h1">Header one</para><para style="h2">Header two</para>
            <chapter number="1" style="c"/>
            <para style="p"><verse number="1" style="v"/>Words.</para></usx>
            """).TypographyParagraphs;

        Assert.Equal(new[] { "Header", "Words." }, p.Select(x => x.Text));
        Assert.Equal(new[] { TypographyKind.BookTitle, TypographyKind.Prose }, p.Select(x => x.Kind));
    }

    [Fact]
    public void Chapter_Label_Is_Not_Shown_And_A_Description_Is_A_Heading()
    {
        var p = Parse("""
            <usx version="3.0"><book code="GEN" style="id">Test</book><para style="cl">Chapter</para>
            <chapter number="2" style="c"/>
            <para style="cl">Chapter Two</para><para style="cd">About the boats.</para>
            <para style="p"><verse number="1" style="v"/>Words.</para></usx>
            """).TypographyParagraphs;

        Assert.Equal(new[] { "Test", "About the boats.", "Words." }, p.Select(x => x.Text));
        Assert.Equal(TypographyKind.SectionHeading, p[1].Kind);
        Assert.True(p[1].IsHeading);
        Assert.Equal(new int?[] { null, null, 2 }, p.Select(x => x.ChapterDropCap));
    }

    [Theory]
    [InlineData("ms")]
    [InlineData("ms1")]
    [InlineData("ms2")]
    public void A_Range_Line_In_Mr_Under_A_Book_Division_Is_Not_Shown(string style)
    {
        var p = Parse($"""
            <usx version="3.0"><book code="PSA" style="id">Test</book><chapter number="1" style="c"/>
            <para style="{style}">BOOK I</para><para style="mr">Songs 1–41</para>
            <para style="p"><verse number="1" style="v"/>Words.</para></usx>
            """).TypographyParagraphs;

        Assert.Equal(new[] { "Test", "BOOK I", "Words." }, p.Select(x => x.Text));
    }

    [Theory] // no numbers, a verse of its own, or no division just before it: not a range line
    [InlineData("<para style=\"ms\">PART</para><para style=\"mr\">The early songs</para>", "The early songs")]
    [InlineData("<para style=\"ms\">PART</para><para style=\"mr\"><verse number=\"1\" style=\"v\"/>2 boats</para>", "2 boats")]
    [InlineData("<para style=\"s1\">PART</para><para style=\"mr\">Songs 1–41</para>", "Songs 1–41")]
    public void Any_Other_Mr_Stays_A_Heading(string paragraphs, string text)
    {
        var p = Parse($"""
            <usx version="3.0"><book code="PSA" style="id">Test</book><chapter number="1" style="c"/>{paragraphs}</usx>
            """).TypographyParagraphs;

        Assert.Equal((text, TypographyKind.SectionHeading), (p[^1].Text, p[^1].Kind));
    }

    [Theory]
    [InlineData("q4", 4)]
    [InlineData("qm", 1)]
    [InlineData("qm1", 1)]
    [InlineData("qm2", 2)]
    [InlineData("qm3", 3)]
    public void Deeper_And_Embedded_Poetry_Is_Poetry(string style, int indent)
    {
        var p = Parse($"""
            <usx version="3.0"><book code="PSA" style="id">Test</book><chapter number="1" style="c"/>
            <para style="{style}"><verse number="1" style="v"/>Sing.</para></usx>
            """).TypographyParagraphs[^1];

        Assert.Equal((TypographyKind.Poetry, indent, indent, true), (p.Kind, p.IndentLevel, p.PoetryIndentLevel, p.IsPoetry));
    }

    [Theory]
    [InlineData(LoadOptions.None)]
    [InlineData(LoadOptions.PreserveWhitespace)]
    public void No_Break_Spaces_Of_The_Source_Stay(LoadOptions options)
    {
        var book = Parse("""
            <usx version="3.0"><book code="GEN" style="id">Test</book><chapter number="1" style="c"/>
            <para style="p"><verse number="1" style="v"/>one\u00A0two “\u202F‘three’\u202F” four\u00A0 five
              <char style="w">six</char>\u00A0<verse number="2" style="v"/> seven\u202F<char style="w">eight</char></para></usx>
            """.Replace("\\u00A0", "\u00A0").Replace("\\u202F", "\u202F"), options);

        Assert.Equal("one\u00A0two “\u202F‘three’\u202F” four\u00A0 five six\u00A0\u00B2\u202Fseven\u202Feight",
            book.TypographyParagraphs[^1].Text);
        // The list that older journals are drawn on collapses them, as it always has.
        Assert.DoesNotContain(book.Paragraphs[^1].Text, c => c is '\u00A0' or '\u202F');
    }

    [Fact] // the loaders keep the source's whitespace, so words and punctuation are spaced as written
    public void Spacing_Follows_The_Source()
    {
        var p = Parse("""
            <usx version="3.0"><book code="GEN" style="id">Test</book><chapter number="1" style="c"/>
            <para style="r">(<ref loc="GEN 5:1">Genesis 5:1</ref>; <ref loc="GEN 6:1">Genesis 6:1</ref>)</para>
            <para style="p">
              <verse number="1" style="v"/><char style="w">one</char> <char style="w">throne</char>”<verse eid="GEN 1:1"/> <verse number="2" style="v"/><char style="nd">Lord</char><note caller="+" style="f"><char style="ft">A.</char></note>’s word<note caller="+" style="f"><char style="ft">B.</char></note> here<verse eid="GEN 1:2"/>
              <verse number="3" style="v"/>end.<optbreak/>Next
            </para></usx>
            """, LoadOptions.PreserveWhitespace).TypographyParagraphs;

        Assert.Equal("(Genesis 5:1; Genesis 6:1)", p[1].Text);
        Assert.Equal("one throne” ²\u202FLord’s word here ³\u202Fend. Next", p[2].Text);
        Assert.Equal(new[] { "¹", "²" }, p[2].Footnotes.Select(x => x.Marker));
    }
}
