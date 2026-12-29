using System.Linq;
using System.Xml.Linq;
using MyBibleApp.Models;
using MyBibleApp.Services;
using Xunit;

namespace MyBibleApp.Journal.Tests.Unit;

public class UsxBibleParserIntroTests
{
    internal const string WithIntro = """
        <usx version="2.6">
          <book code="JON" style="id">Test</book>
          <para style="rem">Copyright © 2000 by Example Publisher</para>
          <para style="h">Jonah</para>
          <para style="mt1">Jonah</para>
          <para style="imt">Introduction</para>
          <para style="im">First intro paragraph.</para>
          <para style="ili1">: A list entry.</para>
          <para style="ili1">A plain entry.</para>
          <para style="ie" />
          <chapter number="1" style="c" />
          <para style="p"><verse number="1" style="v" />Opening words.</para>
          <para style="iex">[A note inside the chapter.]</para>
        </usx>
        """;

    private static BibleBook Parse(string xml) => new UsxBibleParser().Parse(XDocument.Parse(xml));

    [Fact] // today's list, for journals at version 3 and earlier
    public void Paragraphs_Are_Unchanged()
    {
        var p = Parse(WithIntro).Paragraphs;

        Assert.Equal(new[] { "Copyright © 2000 by Example Publisher", "First intro paragraph.", ": A list entry.",
            "A plain entry.", "¹Opening words.", "[A note inside the chapter.]" }, p.Select(x => x.Text));
        Assert.Equal(new int?[] { 1, null, null, null, 1, null }, p.Select(x => x.ChapterDropCap));
        Assert.All(p, x => Assert.Equal(FrontMatterKind.None, x.FrontMatter));
    }

    [Fact]
    public void Intro_Layout_Orders_Front_Matter_And_Keeps_One_Chapter_Number()
    {
        var p = Parse(WithIntro).IntroLayoutParagraphs;

        Assert.Equal(new[] { "Jonah", "Introduction", "First intro paragraph.", "• A list entry.", "A plain entry.",
            "Copyright © 2000 by Example Publisher", "¹Opening words.", "[A note inside the chapter.]" },
            p.Select(x => x.Text));
        Assert.Equal(new[] { FrontMatterKind.Title, FrontMatterKind.Heading, FrontMatterKind.None, FrontMatterKind.None,
            FrontMatterKind.None, FrontMatterKind.Copyright, FrontMatterKind.None, FrontMatterKind.None },
            p.Select(x => x.FrontMatter));
        Assert.Equal(new int?[] { null, null, null, null, null, null, 1, null }, p.Select(x => x.ChapterDropCap));
        Assert.All(p, x => Assert.Equal(1, x.StartChapter));
    }

    [Fact]
    public void Intro_Without_A_Heading_Still_Gets_A_Title()
    {
        var p = Parse(WithIntro.Replace("""<para style="imt">Introduction</para>""", "")).IntroLayoutParagraphs;

        Assert.Equal(FrontMatterKind.Title, p[0].FrontMatter);
        Assert.Equal("First intro paragraph.", p[1].Text);
    }

    [Fact]
    public void Book_Without_An_Introduction_Has_One_List()
    {
        var book = Parse("""
            <usx version="3.0"><book code="JON" style="id">Test</book><para style="mt1">Jonah</para>
            <chapter number="1" style="c" /><para style="p"><verse number="1" style="v" />Words.</para></usx>
            """);

        Assert.Same(book.Paragraphs, book.IntroLayoutParagraphs);
    }
}
