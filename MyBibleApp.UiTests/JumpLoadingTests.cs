using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;
using Reader = MyBibleApp.UiTests.ChapterScrollRailTests.Reader;

namespace MyBibleApp.UiTests;

/// <summary>Far jumps build only what fills the screen, and resting the scrollbar thumb loads text.</summary>
public class JumpLoadingTests
{
    private static ListBox List(Reader r) => r.Main.FindByName<ListBox>("ParagraphList")!;

    private static List<int> BuiltChapters(Reader r) =>
        List(r).Items.Cast<BibleParagraph>().Select(p => p.StartChapter).Distinct().ToList();

    private static string Header(Reader r) =>
        (r.Window.FindByName<Button>("HeaderLookupButton")!.Content as TextBlock)!.Text!;

    private static IEnumerable<(BibleParagraph Paragraph, double Top, double Bottom)> Rows(Reader r) =>
        List(r).GetVisualDescendants().OfType<ListBoxItem>()
            .Where(i => i.DataContext is BibleParagraph && i.Bounds.Height > 0)
            .Select(i => (Paragraph: (BibleParagraph)i.DataContext!, Top: i.TranslatePoint(default, r.Scroll)!.Value.Y, i))
            .Select(x => (x.Paragraph, x.Top, x.Top + x.i.Bounds.Height));

    private static double TopOfChapter(Reader r, int chapter) =>
        Rows(r).Where(x => x.Paragraph.StartChapter == chapter).Min(x => x.Top);

    private static bool TextUnderReadingLine(Reader r, int chapter)
    {
        var y = r.Rail.ThumbFraction * r.Scroll.Viewport.Height;
        return Rows(r).Any(x => x.Paragraph.StartChapter == chapter && x.Top <= y + 1 && x.Bottom >= y - 1);
    }

    private static void Pause(int ms)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        UiTestHelpers.WaitUntil(() => DateTime.UtcNow >= deadline);
    }

    [Fact]
    public async Task A_Jump_Builds_The_Target_Chapter_And_No_Neighbours_Up_Front()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 1);

            var jump = reader.Main.NavigateToVerseAsync(90, 1);
            var builtUpFront = BuiltChapters(reader); // before the dispatcher runs anything else

            Assert.Equal(new[] { 90 }, builtUpFront);
            UiTestHelpers.WaitUntil(() => jump.IsCompleted);
        });
    }

    [Fact]
    public async Task A_Jump_To_A_Short_Psalm_Still_Fills_The_Screen()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 1);

            var jump = reader.Main.NavigateToVerseAsync(117, 1);
            Assert.True(UiTestHelpers.WaitUntil(() => jump.IsCompleted));

            Assert.InRange(TopOfChapter(reader, 117), -1, 1);
            Assert.True(Rows(reader).Max(x => x.Bottom) >= reader.Scroll.Viewport.Height);
            reader.Window.Screenshot("jump-short-psalm");
        });
    }

    [Fact]
    public async Task The_Text_Stays_Put_While_The_Neighbours_Load()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 1);

            var jump = reader.Main.NavigateToVerseAsync(90, 1);
            Assert.True(UiTestHelpers.WaitUntil(() => jump.IsCompleted));
            var before = TopOfChapter(reader, 90);

            Pause(1500);

            Assert.Contains(89, BuiltChapters(reader));
            Assert.InRange(TopOfChapter(reader, 90), before - 1, before + 1);
            Assert.Equal("Psalms 90:1", Header(reader));
        });
    }

    [Fact]
    public async Task A_Verse_Jump_Into_Poetry_Lands_On_That_Verse()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 1);

            var jump = reader.Main.NavigateToVerseAsync(90, 10);
            Assert.True(UiTestHelpers.WaitUntil(() => jump.IsCompleted));
            Pause(500);

            var top = Rows(reader).Where(x => x.Bottom > 4).OrderBy(x => x.Top).First().Paragraph;
            Assert.Equal((90, 10), (top.StartChapter, top.StartVerse));
        });
    }

    [Fact]
    public async Task Restoring_A_Tab_Position_Still_Loads_The_Neighbours()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 1);

            // What a tab switch does: scroll events off, jump, on again.
            reader.Main.SuppressScrollEvents();
            var jump = reader.Main.NavigateToVerseAndUnsuppressAsync(90, 1);
            Assert.True(UiTestHelpers.WaitUntil(() => jump.IsCompleted));
            Pause(1000);

            Assert.Contains(89, BuiltChapters(reader));
            Assert.InRange(TopOfChapter(reader, 90), -1, 1);
        });
    }

    [Fact]
    public async Task Neighbours_Loading_Is_Not_Mistaken_For_Scrolling()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 1);
            reader.LeaveRail();
            reader.WaitForFade();

            reader.Main.SuppressScrollEvents();
            var jump = reader.Main.NavigateToVerseAndUnsuppressAsync(90, 1);
            Assert.True(UiTestHelpers.WaitUntil(() => jump.IsCompleted));
            var revealed = false;
            var deadline = DateTime.UtcNow.AddMilliseconds(1000);
            UiTestHelpers.WaitUntil(() => (revealed |= reader.Rail.IsRevealed) || DateTime.UtcNow >= deadline);

            Assert.Contains(89, BuiltChapters(reader)); // the chapter above did arrive
            Assert.False(revealed, "the scrollbar appeared with nobody scrolling");
        });
    }

    [Fact]
    public async Task The_Header_Follows_The_Thumb_While_Dragging()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 1);

            foreach (var target in new[] { 0.6, 0.2 })
                reader.Drag(target, () =>
                    Assert.StartsWith($"Psalms {reader.Rail.ThumbChapter}:", Header(reader)));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resting_The_Thumb_Loads_The_Text_And_Release_Does_Not_Move_It(bool infiniteScroll)
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 1, infiniteScroll);

            double heldTop = 0;
            var chapter = 0;
            reader.Drag(0.6, () =>
            {
                Pause(500);
                chapter = reader.Rail.ThumbChapter;
                Assert.True(TextUnderReadingLine(reader, chapter), $"no Psalm {chapter} text under the reading line while held");
                heldTop = TopOfChapter(reader, chapter);
                reader.Window.Screenshot($"jump-thumb-rest-{infiniteScroll}");
            });

            Assert.InRange(TopOfChapter(reader, chapter), heldTop - 1, heldTop + 1);
        });
    }

    [Fact]
    public async Task Moving_On_After_A_Rest_Loads_The_New_Place()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 1);

            var chapter = 0;
            reader.Drag(0.3, () =>
            {
                Pause(500);
                var x = reader.Rail.ThumbRect.Left + 4;
                reader.Window.MouseMove(reader.InWindow(x, reader.YFor(0.75)), RawInputModifiers.LeftMouseButton);
                Pause(500);
                chapter = reader.Rail.ThumbChapter;
                Assert.True(TextUnderReadingLine(reader, chapter));
            });

            // Release goes by where the thumb was last dragged to.
            Assert.InRange(reader.Rail.ThumbFraction, 0.74, 0.76);
            Assert.True(TextUnderReadingLine(reader, chapter));
        });
    }

    // Ink is anchored to paragraphs, and a jump now rebuilds far less around it.
    [Fact]
    public async Task Ink_Stays_With_Its_Paragraph_After_Jumping_Away_And_Back()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = ChapterScrollRailTests.Open("Psalms", 90);
            var ink = reader.Main.FindByName<InkOverlayCanvas>("InkOverlay")!;
            ink.PenColor = Color.FromArgb(255, 255, 0, 0);

            var row = Rows(reader).Where(x => x.Top > 200).OrderBy(x => x.Top).First();
            var y = row.Top + 10;
            ink.StartStroke(new Point(60, y));
            ink.ContinueStroke(new Point(130, y));
            ink.ContinueStroke(new Point(200, y));
            ink.EndStroke();
            Pause(300);
            reader.Window.Screenshot("jump-ink-drawn");
            Console.WriteLine($"DIAG drew at y={y} row={row.Paragraph.StartChapter}:{row.Paragraph.StartVerse} rowTop={row.Top} now={TopOfChapter(reader, 90)} offset={reader.Scroll.Offset.Y} built={string.Join(",", BuiltChapters(reader))}");
            var before = InkTop(reader) - TopOfChapter(reader, 90);

            foreach (var chapter in new[] { 10, 90 })
            {
                var jump = reader.Main.NavigateToVerseAsync(chapter, 1);
                Assert.True(UiTestHelpers.WaitUntil(() => jump.IsCompleted));
                Pause(1500); // neighbours load, scroll position is corrected
            }

            Assert.InRange(InkTop(reader) - TopOfChapter(reader, 90), before - 1, before + 1);
            reader.Window.Screenshot("jump-ink");
        });
    }

    /// <summary>Screen Y (in the scroll viewer) of the first pure red pixel: the pen stroke.</summary>
    private static double InkTop(Reader r)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        UiTestHelpers.Settle();
        using var frame = r.Window.CaptureRenderedFrame()!;
        using var pixels = frame.Lock();
        var bgra = pixels.Format == PixelFormat.Bgra8888;
        var row = new byte[pixels.Size.Width * 4];
        for (var y = 0; y < pixels.Size.Height; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(pixels.Address + y * pixels.RowBytes, row, 0, row.Length);
            for (var x = 0; x < row.Length; x += 4)
            {
                var (red, green, blue) = bgra ? (row[x + 2], row[x + 1], row[x]) : (row[x], row[x + 1], row[x + 2]);
                if (red > 230 && green < 40 && blue < 40)
                    return y - r.Scroll.TranslatePoint(default, r.Window)!.Value.Y;
            }
        }

        throw new Xunit.Sdk.XunitException("no ink on screen");
    }
}
