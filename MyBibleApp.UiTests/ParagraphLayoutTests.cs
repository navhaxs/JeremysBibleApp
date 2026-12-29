using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Services.Sync;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;
using static MyBibleApp.UiTests.Support.ReaderTestActions;

namespace MyBibleApp.UiTests;

/// <summary>
/// Layout engines v1 to v4, which journals saved under them keep. From v3 a chapter that opens with body text shows its number on its own line, and footnote chips
/// sit in the right gutter instead of taking width from the text. Journals saved under v1/v2 must keep the layout
/// they were drawn on (their ink anchors depend on it), so they render with the frozen legacy template.
/// </summary>
public class ParagraphLayoutTests
{
    // Narrow journal column so the journal-mode cases wrap like a phone.
    private const double JournalColumnDip = 360;

    private static LongPressSelectableTextBlock VisibleText(ListBoxItem item) =>
        item.Find<LongPressSelectableTextBlock>(t => t.IsEffectivelyVisible)!;

    private static TextBlock? ChapterNumber(ListBoxItem item) =>
        item.Find<TextBlock>(t => t.FontSize == 44 && t.IsEffectivelyVisible);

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

    // ── chapter title ────────────────────────────────────────────────────────

    /// <summary>Window Y of the baseline of a text block's last line.</summary>
    private static double LastBaseline(Window window, TextBlock text)
    {
        var lines = text.TextLayout.TextLines;
        return text.RectIn(window).Top + lines.Take(lines.Count - 1).Sum(l => l.Height) + lines[^1].Baseline;
    }

    /// <summary>The chapter number and heading of the chapter on screen.</summary>
    private static (TextBlock Number, LongPressSelectableTextBlock Title) ChapterTitle(MainView main, int chapter)
    {
        var opener = Realized(main).First(x => x.Para.StartChapter == chapter && x.Para.HasChapterDropCap);
        Assert.True(opener.Para.HasInlineChapterNumber, $"chapter {chapter} should open with a heading");
        return (ChapterNumber(opener.Item)!, VisibleText(opener.Item));
    }

    /// <summary>
    /// Haggai with an invented chapter 2 title long enough to wrap on a phone, until disposed. Parsed books are
    /// cached for the whole run, so use a book no other test opens.
    /// </summary>
    private sealed class HaggaiWithLongTitle : IDisposable
    {
        private readonly string _path = Path.Combine(AppPaths.UsxCacheDirectory, "hag.usx");
        private readonly string _original;

        public HaggaiWithLongTitle()
        {
            _original = File.ReadAllText(_path);
            var patched = new System.Text.RegularExpressions.Regex("(<chapter number=\"2\"[^>]*/>\\s*<para style=\"s1\">)[^<]*")
                .Replace(_original, "$1An invented chapter title that is long enough to wrap onto a second line", 1);
            Assert.NotEqual(_original, patched);
            File.WriteAllText(_path, patched);
        }

        public void Dispose() => File.WriteAllText(_path, _original);
    }

    [Theory] // v4
    [InlineData("John", 15, 1)]
    [InlineData("Haggai", 2, 2)]
    public async Task Chapter_Title_Sits_On_The_Chapter_Numbers_Baseline(string book, int chapter, int minimumLines)
    {
        await HeadlessSession.RunAsync(async () =>
        {
            using var _ = new HaggaiWithLongTitle();
            var (window, main) = Open(journalVersion: 4);
            GoTo(window, main, book, chapter);

            var (number, heading) = ChapterTitle(main, chapter);
            Assert.True(heading.TextLayout.TextLines.Count >= minimumLines, "heading should wrap");
            window.Screenshot($"chapter-title-{minimumLines}-line");
            Assert.Equal(LastBaseline(window, number), LastBaseline(window, heading), 1.0);
            await Task.CompletedTask;
        });
    }

    [Fact] // ink drawn on a v3 journal's chapter title must stay on it
    public async Task Journal_Saved_Under_V3_Keeps_The_Title_Top_Aligned()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var (window, main) = Open(journalVersion: null);
            GoTo(window, main, "John", 15);
            foreach (var (version, onBaseline) in new[] { (3, false), (4, true) })
            {
                main.SetJournalLayout(new JournalLayout { LayoutEngineVersion = version, TextColumnWidthDip = JournalColumnDip });
                UiTestHelpers.Settle();

                var (number, heading) = ChapterTitle(main, 15);
                var gap = LastBaseline(window, number) - LastBaseline(window, heading);
                Assert.True(onBaseline ? Math.Abs(gap) <= 1 : gap > 8, $"journal {version}: baseline gap {gap:F1}");
            }
            await Task.CompletedTask;
        });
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
        // A jump this big briefly shows the scroll rail over the gutter.
        var rail = main.FindByName<ChapterScrollRail>("ReaderScrollRail")!;
        Assert.True(UiTestHelpers.WaitUntil(() => !rail.IsRevealed, 5000), "scroll rail never faded after the scroll stopped");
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
        var trackLeft = rail.RectIn(window).Right - ChapterScrollRail.TrackWidth;
        Assert.True(chipRect.X >= withText.Right - 0.5, $"chip (x {chipRect.X:F1}) should be outside the text column (right edge {withText.Right:F1})");
        Assert.True(chipRect.Right <= trackLeft + 0.5, $"chip (right {chipRect.Right:F1}) must not overlap the scrollbar track (left {trackLeft:F1})");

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

    [Theory] // the margin pan must not swallow a finger on a chip
    [InlineData(null)] // gutter chips of the current layout
    [InlineData(4)]    // gutter chips of the older one
    [InlineData(2)]    // legacy chips, inside the text column
    public async Task Touch_On_A_Footnote_Chip_Taps_It_Or_Pans_From_It(int? journalVersion)
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var (window, main) = Open(journalVersion);
            GoTo(window, main, "John", 15);
            var withFn = Realized(main).First(x => x.Para.StartChapter == 15 && x.Para.IsBodyText && x.Para.HasFootnotes && !x.Para.HasChapterDropCap);
            withFn.Item.BringIntoView();
            UiTestHelpers.Settle();
            var rail = main.FindByName<ChapterScrollRail>("ReaderScrollRail")!;
            Assert.True(UiTestHelpers.WaitUntil(() => !rail.IsRevealed, 5000), "scroll rail never faded after the scroll stopped");

            var chip = withFn.Item.Find<Button>(b => b.Classes.Any(c => c.StartsWith("footnote-")))!;
            var flyout = (Flyout)typeof(MainView).GetField("_footnoteFlyout", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(main)!;
            var at = chip.CentreIn(window);

            var finger = window.TouchBegin(at);
            window.TouchEnd(finger, at);
            Assert.True(UiTestHelpers.WaitUntil(() => flyout.IsOpen), "touch tap on a chip should open the footnote flyout");
            UiTestHelpers.Settle();
            window.Screenshot($"footnote-touch-tap-v{journalVersion?.ToString() ?? "current"}");
            flyout.Hide();
            UiTestHelpers.Settle();

            // A drag that starts on the chip still scrolls the text and opens nothing.
            var scroll = main.FindByName<ListBox>("ParagraphList")!.GetVisualDescendants().OfType<ScrollViewer>().First();
            var offset = scroll.Offset.Y;
            finger = window.TouchBegin(at);
            for (var step = 1; step <= 10; step++)
                window.TouchMove(finger, at - new Vector(0, 10 * step));
            window.TouchEnd(finger, at - new Vector(0, 100));
            UiTestHelpers.Settle();

            Assert.True(scroll.Offset.Y > offset + 50, $"drag from a chip should pan the text (offset {offset:F0} -> {scroll.Offset.Y:F0})");
            Assert.False(flyout.IsOpen, "a drag is not a tap");

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task V3_Layout_Stacks_Chapter_Number_And_Moves_Footnote_Chips_To_Gutter(int journalVersion)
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

            // A newer journal does not inherit it.
            main.SetJournalLayout(new JournalLayout { LayoutEngineVersion = 4, TextColumnWidthDip = JournalColumnDip });
            UiTestHelpers.Settle();
            AssertChapterNumbers(window, main, expectLegacy: false);

            window.Close();
            await Task.CompletedTask;
        });
    }
}
