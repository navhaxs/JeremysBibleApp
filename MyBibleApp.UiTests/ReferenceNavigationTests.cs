using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MyBibleApp.Models;
using MyBibleApp.Services;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>Jumping to a chapter from the phone picker lands on it, on screen and in the header.</summary>
public class ReferenceNavigationTests
{
    [Fact]
    public void Text_Before_A_Chapters_First_Verse_Belongs_To_Verse_One()
    {
        var book = new UsxBibleParser().Parse(XDocument.Parse(
            """
            <usx version="3.0">
              <book code="PSA" style="id">Psalms</book>
              <chapter number="118" style="c" />
              <para style="q1"><verse number="29" style="v" />Give thanks.</para>
              <chapter number="119" style="c" />
              <para style="qa">ALEPH</para>
              <para style="q1"><verse number="1" style="v" />Blessed.</para>
            </usx>
            """));

        var opening = book.Paragraphs.Single(p => p.Text == "ALEPH");
        Assert.Equal(119, opening.StartChapter);
        Assert.Equal(1, opening.StartVerse);
    }

    // Psalm 119 opens with acrostic titles ahead of verse 1, and follows a chapter ending at verse 29.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Picker_Go_Lands_On_The_Chapter(bool infiniteScroll)
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var main = window.FindByName<MainView>("MainView")!;
            var vm = (ScriptureViewModel)main.DataContext!;
            Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupBooks.Any(b => b.Name == "Psalms")), "book list never loaded");

            var wasInfinite = vm.AppVM.IsInfiniteScrollEnabled;
            vm.AppVM.IsInfiniteScrollEnabled = infiniteScroll;
            try
            {
                vm.SelectedLookupBook = vm.LookupBooks.Single(b => b.Name == "Psalms");
                Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupChapters.Count >= 119), "chapter list never loaded");
                vm.SelectedLookupChapter = 119;
                Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupVerses.Count > 0 && vm.SelectedLookupVerse == 1),
                    "verse list never loaded");

                // Left part of the header button: at phone width its centre runs under the neighbouring toolbar icons.
                var header = window.FindByName<Button>("HeaderLookupButton")!;
                var centre = header.CentreIn(window);
                window.ClickAt(new Point(centre.X - header.Bounds.Width / 2 + 40, centre.Y));
                window.Click(window.FindByName<Button>("CompactLookupGoButton")!);

                // Let the scroll-driven updates that follow the jump run before judging where it landed.
                var deadline = DateTime.UtcNow.AddMilliseconds(600);
                UiTestHelpers.WaitUntil(() => DateTime.UtcNow >= deadline);
                window.Screenshot($"goto-psalm119-{(infiniteScroll ? "infinite" : "single-chapter")}");

                Assert.Equal("Psalms 119:1", (header.Content as TextBlock)?.Text);
                Assert.Equal(119, vm.SelectedLookupChapter);
                Assert.Equal(1, vm.SelectedLookupVerse);

                var list = main.FindByName<ListBox>("ParagraphList")!;
                var scroll = list.Find<ScrollViewer>()!;
                var top = list.GetVisualDescendants().OfType<ListBoxItem>()
                    .Select(i => (Top: i.TranslatePoint(default, scroll)!.Value.Y, i.Bounds.Height,
                        Paragraph: (BibleParagraph)i.DataContext!))
                    .Where(x => x.Height > 0 && x.Top + x.Height > 1)
                    .MinBy(x => x.Top);
                Assert.Equal(119, top.Paragraph.StartChapter);
                var opening = list.Items.Cast<BibleParagraph>().First(p => p.StartChapter == 119);
                Assert.True(ReferenceEquals(opening, top.Paragraph), "the chapter's opening should be at the top of the screen");
                Assert.InRange(top.Top, -1, 1);
            }
            finally
            {
                vm.AppVM.IsInfiniteScrollEnabled = wasInfinite;
            }
        });
    }
}
