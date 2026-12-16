using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Services.Sync;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>
/// Layout engine v3: a chapter that opens with body text shows its number on its own line, and footnote chips
/// sit in the right gutter instead of taking width from the text. Journals saved under v1/v2 must keep the layout
/// they were drawn on (their ink anchors depend on it), so they render with the frozen legacy template.
/// </summary>
public class ParagraphLayoutTests
{
    // Narrow journal column so the journal-mode cases wrap like a phone.
    private const double JournalColumnDip = 360;

    private static string? HeaderText(Window window) =>
        (window.FindByName<Button>("HeaderLookupButton")?.Content as TextBlock)?.Text;

    private static IEnumerable<(ListBoxItem Item, BibleParagraph Para)> Realized(MainView main) =>
        main.FindByName<ListBox>("ParagraphList")!.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(i => i.DataContext is BibleParagraph)
            .Select(i => (i, (BibleParagraph)i.DataContext!));

    private static LongPressSelectableTextBlock VisibleText(ListBoxItem item) =>
        item.Find<LongPressSelectableTextBlock>(t => t.IsEffectivelyVisible)!;

    private static TextBlock? ChapterNumber(ListBoxItem item) =>
        item.Find<TextBlock>(t => t.FontSize == 44 && t.IsEffectivelyVisible);

    /// <summary>Navigates like a user: pick book/chapter, open the phone picker, press Go.</summary>
    private static void GoTo(Window window, MainView main, string book, int chapter)
    {
        var vm = (ScriptureViewModel)main.DataContext!;
        vm.SelectedLookupBook = vm.LookupBooks.Single(b => b.Name == book);
        Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupChapters.Count >= chapter), "chapter list never loaded");
        vm.SelectedLookupChapter = chapter;
        Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupVerses.Count > 0 && vm.SelectedLookupVerse == 1), "verse list never loaded");

        // Left part of the header button: at phone width its centre runs under the neighbouring toolbar icons.
        var header = window.FindByName<Button>("HeaderLookupButton")!;
        var c = header.CentreIn(window);
        window.ClickAt(new Point(c.X - header.Bounds.Width / 2 + 40, c.Y));
        window.Click(window.FindByName<Button>("CompactLookupGoButton")!);

        Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) == $"{book} {chapter}:1"), $"never navigated to {book} {chapter}");
        Assert.True(UiTestHelpers.WaitUntil(() =>
                Realized(main).Count(x => x.Para.StartChapter == chapter && x.Item.Bounds.Height > 0) >= 3),
            $"{book} {chapter} paragraphs never laid out");
        UiTestHelpers.Settle();
    }

    private static (MainWindow Window, MainView Main) Open(int? journalVersion)
    {
        var window = UiTestHelpers.OpenMainWindow(390, 844);
        var main = window.FindByName<MainView>("MainView")!;
        Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) is { Length: > 0 } t && t != "Bible content unavailable"));
        if (journalVersion is { } v)
        {
            main.SetJournalLayout(new JournalLayout { LayoutEngineVersion = v, TextColumnWidthDip = JournalColumnDip });
            UiTestHelpers.Settle();
        }
        return (window, main);
    }

    // ── chapter number ───────────────────────────────────────────────────────

    /// <summary>
    /// Every chapter in the cached text opens with a section heading, but some translations (and the user's device)
    /// have chapters that open straight into body text (e.g. John 16). Recreate that by stripping Ruth 2's heading
    /// from this run's cache copy until disposed. (Ruth is used by no other test, so nothing else sees the edit.)
    /// </summary>
    private sealed class RuthTwoWithoutHeading : IDisposable
    {
        private const string Heading = "<para style=\"s1\">Boaz Meets Ruth</para>";
        private readonly string _path = Path.Combine(AppPaths.UsxCacheDirectory, "rut.usx");
        private readonly string _original;

        public RuthTwoWithoutHeading()
        {
            _original = File.ReadAllText(_path);
            Assert.Contains(Heading, _original); // cached text changed? then pick another chapter
            File.WriteAllText(_path, _original.Replace(Heading, ""));
        }

        public void Dispose() => File.WriteAllText(_path, _original);
    }

    private static void AssertChapterNumbers(Window window, MainView main, bool expectLegacy)
    {
        // Ruth 2 (patched) opens with body text and no heading.
        GoTo(window, main, "Ruth", 2);
        var first = Realized(main).First(x => x.Para.StartChapter == 2 && x.Para.HasChapterDropCap);
        Assert.True(first.Para.HasStackedChapterNumber,
            $"Ruth 2 should open with body text, but it is: heading={first.Para.IsHeading} xref={first.Para.IsParallelReference} " +
            $"dropcap={first.Para.ChapterDropCap} text='{first.Para.Text[..Math.Min(60, first.Para.Text.Length)]}'");
        var other = Realized(main).First(x => x.Para.StartChapter == 2 && x.Para.IsBodyText && !x.Para.HasChapterDropCap && !x.Para.IsPoetry);

        var firstText = VisibleText(first.Item).RectIn(window);
        var otherText = VisibleText(other.Item).RectIn(window);
        var number = ChapterNumber(first.Item)!.RectIn(window);
        window.Screenshot(expectLegacy ? "layout-legacy-chapter-opens-with-body" : "layout-v3-chapter-opens-with-body");

        if (expectLegacy)
        {
            Assert.True(firstText.X > otherText.X + 20, $"legacy layout should indent the drop-cap paragraph (text x {firstText.X:F1} vs {otherText.X:F1})");
            Assert.True(number.Right <= firstText.X + 0.5 && number.Top < firstText.Bottom, "legacy number should sit beside the text");
        }
        else
        {
            Assert.True(Math.Abs(firstText.X - otherText.X) < 0.5, $"chapter-opening text must not be indented (x {firstText.X:F1} vs {otherText.X:F1})");
            Assert.True(number.Bottom <= firstText.Top + 0.5, $"chapter number (bottom {number.Bottom:F1}) should be on its own line above the text (top {firstText.Top:F1})");
        }
    }

    // ── footnote chips ───────────────────────────────────────────────────────

    private static void AssertFootnoteChips(Window window, MainView main, bool expectLegacy)
    {
        GoTo(window, main, "John", 15);

        // John 15 opens with a heading, so its number stays inline beside it in every layout.
        var opener = Realized(main).First(x => x.Para.StartChapter == 15 && x.Para.HasChapterDropCap);
        Assert.True(opener.Para.HasInlineChapterNumber, "John 15 should open with a heading");
        var openerNumber = ChapterNumber(opener.Item)!.RectIn(window);
        var openerText = VisibleText(opener.Item).RectIn(window);
        Assert.True(openerNumber.Right <= openerText.X + 0.5 && openerNumber.Top < openerText.Bottom, "heading's chapter number should stay inline beside it");

        var withFn = Realized(main).First(x => x.Para.StartChapter == 15 && x.Para.IsBodyText && x.Para.HasFootnotes && !x.Para.HasChapterDropCap);
        var without = Realized(main).First(x => x.Para.StartChapter == 15 && x.Para.IsBodyText && !x.Para.HasFootnotes && !x.Para.HasChapterDropCap && !x.Para.IsPoetry);
        // The whole chapter is realized, so this paragraph may be far below the viewport: scroll to it before tapping.
        withFn.Item.BringIntoView();
        UiTestHelpers.Settle();
        // A jump this big briefly shows the chapter-marker labels over the gutter (they hide 800ms after scrolling stops).
        var markers = main.FindByName<Canvas>("ChapterMarkersCanvas")!;
        Assert.True(UiTestHelpers.WaitUntil(() => !markers.IsVisible, 5000), "chapter markers never hid after the scroll stopped");
        var withText = VisibleText(withFn.Item).RectIn(window);
        var withoutText = VisibleText(without.Item).RectIn(window);
        window.Screenshot(expectLegacy ? "layout-legacy-john15" : "layout-v3-john15");

        // The text column must be the same in both layouts (that is what keeps ink anchors valid): the left padding
        // is 24 and the right gutter is 32 on a phone. In journal mode the list is offset, so compare to the list.
        var list = main.FindByName<ListBox>("ParagraphList")!.RectIn(window);
        Assert.Equal(list.Right - 32, withoutText.Right, 0.5);
        Assert.Equal(list.X + 24, withoutText.X, 0.5);

        if (expectLegacy)
        {
            Assert.True(withText.Width < withoutText.Width - 20,
                $"legacy chips should take a column from the text (width {withText.Width:F1} vs {withoutText.Width:F1})");
            return;
        }

        Assert.True(Math.Abs(withText.Width - withoutText.Width) < 0.5,
            $"footnote chips must not take text width ({withText.Width:F1} vs {withoutText.Width:F1})");

        var chip = withFn.Item.Find<Button>(b => b.Classes.Contains("footnote-gutter-chip"))!;
        var chipRect = chip.RectIn(window);
        var track = window.FindByName<Border>("ReaderProgressTrack")!.RectIn(window);
        Assert.True(chipRect.X >= withText.Right - 0.5, $"chip (x {chipRect.X:F1}) should be outside the text column (right edge {withText.Right:F1})");
        Assert.True(chipRect.Right <= track.X + 0.5, $"chip (right {chipRect.Right:F1}) must not overlap the scrollbar track (left {track.X:F1})");

        // A real tap on the chip, in the gutter, must open the footnote.
        var footnote = (BibleFootnote)chip.DataContext!;
        var hit = window.InputHitTest(chip.CentreIn(window)) as Visual;
        var hitChain = string.Join(" < ", hit?.GetSelfAndVisualAncestors().Take(5).Select(v => v.GetType().Name) ?? []);
        window.Click(chip);
        var flyout = (Flyout)typeof(MainView).GetField("_footnoteFlyout", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(main)!;
        Assert.True(UiTestHelpers.WaitUntil(() => flyout.IsOpen),
            $"tapping a gutter chip should open the footnote flyout. Pointer hit: [{hitChain}]; chip rect {chipRect}");
        Assert.Equal(footnote.Text, ((SelectableTextBlock)((Border)flyout.Content!).Child!).Text);
    }

    [Theory]
    [InlineData(null)] // no journal active
    [InlineData(3)]    // a journal created under the current engine
    public async Task V3_Layout_Stacks_Chapter_Number_And_Moves_Footnote_Chips_To_Gutter(int? journalVersion)
    {
        await HeadlessSession.RunAsync(async () =>
        {
            using var _ = new RuthTwoWithoutHeading();
            var (window, main) = Open(journalVersion);
            AssertChapterNumbers(window, main, expectLegacy: false);
            AssertFootnoteChips(window, main, expectLegacy: false);
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Journal_Saved_Under_V2_Keeps_The_Legacy_Layout()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            using var _ = new RuthTwoWithoutHeading();
            var (window, main) = Open(journalVersion: 2);
            AssertChapterNumbers(window, main, expectLegacy: true);
            AssertFootnoteChips(window, main, expectLegacy: true);

            // Leaving the journal returns to the current layout.
            main.SetJournalLayout(null);
            UiTestHelpers.Settle();
            AssertChapterNumbers(window, main, expectLegacy: false);

            window.Close();
            await Task.CompletedTask;
        });
    }
}
