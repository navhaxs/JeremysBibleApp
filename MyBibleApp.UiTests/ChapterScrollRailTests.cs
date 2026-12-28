using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

public class ChapterScrollRailTests
{
    internal sealed record Reader(MainWindow Window, MainView Main, ChapterScrollRail Rail)
    {
        public ScrollViewer Scroll => Main.FindByName<ListBox>("ParagraphList")!.Find<ScrollViewer>()!;

        public Point InWindow(double railX, double railY) => Rail.RectIn(Window).Position + new Vector(railX, railY);

        private double TrackX => Rail.Bounds.Width - ChapterScrollRail.TrackWidth / 2;

        /// <summary>Mouse onto the track, which brings a faded rail back.</summary>
        public void HoverTrack()
        {
            Window.MouseMove(InWindow(TrackX, Rail.Bounds.Height / 2));
            UiTestHelpers.Settle();
        }

        public void LeaveRail()
        {
            Window.MouseMove(new Point(20, 400));
            UiTestHelpers.Settle();
        }

        public void WaitForFade() =>
            Assert.True(UiTestHelpers.WaitUntil(() => !Rail.IsRevealed, 5000), "rail never faded");

        /// <summary>Where on the rail a pointer must be for the thumb to sit at <paramref name="fraction"/>.</summary>
        public double YFor(double fraction)
        {
            var (low, high) = (0.0, Rail.Bounds.Height);
            for (var i = 0; i < 40; i++)
            {
                var mid = (low + high) / 2;
                if (Rail.FractionAt(mid) < fraction) low = mid;
                else high = mid;
            }

            return low;
        }

        /// <summary>Press on the part of the thumb that sticks out past the track, drag, and release.</summary>
        public void Drag(double fraction, Action? whileHeld = null)
        {
            HoverTrack();
            var thumb = Rail.ThumbRect;
            var start = InWindow(thumb.Left + 4, thumb.Center.Y);
            var end = InWindow(thumb.Left + 4, YFor(fraction));
            Window.MouseMove(start);
            Window.MouseDown(start, MouseButton.Left);
            Window.MouseMove(start + new Vector(0, end.Y > start.Y ? 10 : -10), RawInputModifiers.LeftMouseButton);
            Window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            UiTestHelpers.Settle();
            whileHeld?.Invoke();
            Window.MouseUp(end, MouseButton.Left);
            SettleScroll();
        }

        public void SettleScroll()
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(600);
            UiTestHelpers.WaitUntil(() =>
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(); // advances the fade
                return DateTime.UtcNow >= deadline;
            });
        }

        /// <summary>Chapter of the text under the reading line, taken from what is actually on screen.</summary>
        public int ChapterUnderReadingLine()
        {
            var y = Rail.ThumbFraction * Scroll.Viewport.Height;
            return Main.FindByName<ListBox>("ParagraphList")!.GetVisualDescendants().OfType<ListBoxItem>()
                .Where(i => i.DataContext is BibleParagraph)
                .Select(i => (Top: i.TranslatePoint(default, Scroll)!.Value.Y, i.Bounds.Height,
                    Paragraph: (BibleParagraph)i.DataContext!))
                .Where(x => x.Height > 0 && x.Top <= y + 1)
                .OrderByDescending(x => x.Top)
                .First().Paragraph.StartChapter;
        }
    }

    internal static Reader Open(string book, int chapter, bool infiniteScroll = true)
    {
        var window = UiTestHelpers.OpenMainWindow(390, 844);
        var main = window.FindByName<MainView>("MainView")!;
        var vm = (ScriptureViewModel)main.DataContext!;
        vm.AppVM.IsInfiniteScrollEnabled = infiniteScroll;
        Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupBooks.Any(b => b.Name == book)), "book list never loaded");

        vm.SelectedLookupBook = vm.LookupBooks.Single(b => b.Name == book);
        Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupChapters.Count >= chapter), "chapter list never loaded");
        vm.SelectedLookupChapter = chapter;
        Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupVerses.Count > 0 && vm.SelectedLookupVerse == 1));

        var header = window.FindByName<Button>("HeaderLookupButton")!;
        var centre = header.CentreIn(window);
        window.ClickAt(new Point(centre.X - header.Bounds.Width / 2 + 40, centre.Y));
        window.Click(window.FindByName<Button>("CompactLookupGoButton")!);
        Assert.True(UiTestHelpers.WaitUntil(() => (header.Content as TextBlock)?.Text == $"{book} {chapter}:1"),
            $"never navigated to {book} {chapter}; header: {(header.Content as TextBlock)?.Text}");

        var reader = new Reader(window, main, main.FindByName<ChapterScrollRail>("ReaderScrollRail")!);
        reader.SettleScroll();
        return reader;
    }

    [Fact]
    public async Task Dragging_Shows_Marks_And_Release_Keeps_The_Chapter_Under_The_Thumb()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 1);

            // Down a long way, further, near the end, then back up.
            foreach (var target in new[] { 0.45, 0.8, 0.97, 0.2 })
            {
                var held = 0;
                reader.Drag(target, () =>
                {
                    Assert.True(reader.Rail.IsRevealed);
                    Assert.True(reader.Rail.ShowMarks);
                    held = reader.Rail.ThumbChapter;
                    reader.SettleScroll();
                    reader.Window.Screenshot($"chapter-rail-drag-{target * 100:F0}");
                });

                Assert.InRange(reader.Rail.ThumbFraction, target - 0.01, target + 0.01);
                Assert.Equal(held, reader.Rail.ThumbChapter);
                Assert.Equal(held, reader.ChapterUnderReadingLine());
            }

            reader.Window.Screenshot("chapter-rail-released");
        });
    }

    [Fact]
    public async Task Thumb_Reaches_Both_Ends_Of_The_Book()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 1);

            reader.Drag(1);
            Assert.Equal(150, reader.Rail.ThumbChapter);

            reader.Drag(0);
            Assert.Equal(1, reader.Rail.ThumbChapter);
            Assert.Equal(0, reader.Scroll.Offset.Y);
        });
    }

    [Fact]
    public async Task With_One_Chapter_Loaded_The_Thumb_Stays_On_That_Chapter()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 74, infiniteScroll: false);
            Assert.Equal(74, reader.Rail.ThumbChapter);

            reader.Scroll.Offset = new Vector(0, reader.Scroll.Extent.Height);
            reader.SettleScroll();
            Assert.Equal(74, reader.Rail.ThumbChapter);
        });
    }

    [Fact]
    public async Task Thumb_And_Lines_Fade_Out_Together_After_Scrolling_Stops()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 1);
            reader.WaitForFade();

            reader.Drag(0.5);
            Assert.True(reader.Rail.IsRevealed, "should linger after release");
            Assert.True(reader.Rail.ShowMarks, "lines must not vanish ahead of the thumb");

            reader.LeaveRail();
            reader.WaitForFade();
            reader.SettleScroll();
            Assert.Equal(0, reader.Rail.Opacity);
            reader.Window.Screenshot("chapter-rail-faded");

            reader.Scroll.Offset += new Vector(0, 40);
            UiTestHelpers.Settle();
            Assert.True(reader.Rail.IsRevealed, "scrolling should bring it back");
            Assert.False(reader.Rail.ShowMarks, "a gentle scroll shows the thumb only");
        });
    }

    [Fact]
    public async Task Hovering_Keeps_It_And_A_Faded_Thumb_Takes_No_Input()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 1);
            var rail = reader.Rail;
            reader.WaitForFade();

            var thumb = rail.ThumbRect;
            var besideTrack = reader.InWindow(thumb.Left + 4, thumb.Center.Y);
            var onTrack = reader.InWindow(rail.Bounds.Width - 6, thumb.Center.Y);
            Assert.NotSame(rail, reader.Window.InputHitTest(besideTrack));
            Assert.Same(rail, reader.Window.InputHitTest(onTrack));

            reader.HoverTrack();
            var deadline = DateTime.UtcNow.AddSeconds(2.5);
            UiTestHelpers.WaitUntil(() => DateTime.UtcNow >= deadline);
            Assert.True(rail.IsRevealed, "must not fade under the mouse");
            Assert.Same(rail, reader.Window.InputHitTest(besideTrack));
        });
    }

    [Fact]
    public async Task Single_Chapter_Book_Shows_One()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Obadiah", 1);
            Assert.Equal(1, reader.Rail.ThumbChapter);

            reader.Drag(0.6);
            Assert.Equal(1, reader.Rail.ThumbChapter);
        });
    }

    [Fact]
    public async Task Only_The_Track_And_Thumb_Take_Input()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 1);
            var rail = reader.Rail;
            reader.HoverTrack();
            var thumb = rail.ThumbRect;
            var trackX = rail.Bounds.Width - ChapterScrollRail.TrackWidth / 2;

            object? Hit(double x, double y) => reader.Window.InputHitTest(reader.InWindow(x, y));

            Assert.Same(rail, Hit(trackX, rail.Bounds.Height / 2));
            Assert.Same(rail, Hit(thumb.Left + 4, thumb.Center.Y));
            Assert.NotSame(rail, Hit(thumb.Left + 4, rail.Bounds.Height / 2));
        });
    }
}
