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

    private static double ScrollableHeight(Reader reader) =>
        reader.Scroll.Extent.Height - reader.Scroll.Viewport.Height;

    /// <summary>Shows the rail the way it happens with no track to hover: the text moves.</summary>
    private static void RevealByScrolling(Reader reader)
    {
        reader.Scroll.Offset += new Vector(0, 40);
        reader.SettleScroll();
        Assert.True(reader.Rail.IsRevealed);
    }

    private static void TouchDrag(Reader reader, Point from, double dy)
    {
        var finger = reader.Window.TouchBegin(from);
        for (var step = 1; step <= 10; step++)
            reader.Window.TouchMove(finger, from + new Vector(0, dy * step / 10));
        reader.Window.TouchEnd(finger, from + new Vector(0, dy));
        reader.SettleScroll();
    }

    [Fact]
    public async Task Tapping_The_Thumb_Without_Dragging_Moves_Nothing()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 74);
            RevealByScrolling(reader);
            var thumb = reader.Rail.ThumbRect;
            var at = reader.InWindow(thumb.Left + 4, thumb.Center.Y);
            var offset = reader.Scroll.Offset.Y;

            var finger = reader.Window.TouchBegin(at);
            reader.Window.TouchEnd(finger, at);
            reader.SettleScroll();

            Assert.Equal(74, reader.Rail.ThumbChapter);
            Assert.Equal(offset, reader.Scroll.Offset.Y);
        });
    }

    [Fact]
    public async Task A_Finger_Resting_On_The_Thumb_Keeps_It_Showing()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 74);
            RevealByScrolling(reader);
            var thumb = reader.Rail.ThumbRect;
            var at = reader.InWindow(thumb.Left + 4, thumb.Center.Y);

            var finger = reader.Window.TouchBegin(at);
            var deadline = DateTime.UtcNow.AddSeconds(2.5);
            UiTestHelpers.WaitUntil(() => DateTime.UtcNow >= deadline);
            var revealed = reader.Rail.IsRevealed;
            reader.Window.TouchEnd(finger, at);

            Assert.True(revealed, "must not fade under the finger");
        });
    }

    private static Point OnThumb(Reader reader)
    {
        var thumb = reader.Rail.ThumbRect;
        return reader.InWindow(thumb.Left + 4, thumb.Center.Y);
    }

    private static void WaitForHeldSize(Reader reader, double progress) =>
        Assert.True(UiTestHelpers.WaitUntil(() =>
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            return reader.Rail.HeldProgress.Equals(progress);
        }, 5000), $"thumb stuck at {reader.Rail.HeldProgress}");

    private static void AssertGrownClearOfTheFinger(ChapterScrollRail rail)
    {
        var (small, big) = (rail.ThumbRect, rail.DrawnThumbRect);
        Assert.True(big.Width >= 96, $"width {big.Width}");
        Assert.True(big.Height >= 52, $"height {big.Height}");
        Assert.Equal(small.Right, big.Right, 3);
        Assert.InRange(big.Top, -0.001, rail.Bounds.Height - big.Height + 0.001);
    }

    [Fact]
    public async Task A_Finger_On_The_Thumb_Grows_It_Smoothly_And_Lifting_Shrinks_It()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 74);
            RevealByScrolling(reader);
            var rail = reader.Rail;
            var small = rail.ThumbRect;
            var at = OnThumb(reader);
            Assert.Equal(small, rail.DrawnThumbRect);

            var finger = reader.Window.TouchBegin(at);
            Assert.True(rail.HeldProgress < 1, "should grow over time, not jump");
            WaitForHeldSize(reader, 1);

            AssertGrownClearOfTheFinger(rail);
            Assert.Equal(small.Center.Y, rail.DrawnThumbRect.Center.Y, 3);
            Assert.Equal(small, rail.ThumbRect); // drag maths is unchanged
            reader.Window.Screenshot("chapter-rail-held");

            reader.Window.TouchEnd(finger, at);
            Assert.True(rail.HeldProgress > 0, "should shrink over time, not jump");
            WaitForHeldSize(reader, 0);
            Assert.Equal(rail.ThumbRect, rail.DrawnThumbRect);
        });
    }

    [Fact]
    public async Task The_Held_Thumb_Stays_Big_While_Dragged_And_On_Screen_At_Both_Ends()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 1);
            RevealByScrolling(reader);
            var rail = reader.Rail;
            var at = OnThumb(reader);

            var finger = reader.Window.TouchBegin(at);
            WaitForHeldSize(reader, 1);
            AssertGrownClearOfTheFinger(rail);
            reader.Window.Screenshot("chapter-rail-held-top");

            var end = new Point(at.X, reader.InWindow(0, rail.Bounds.Height).Y);
            for (var step = 1; step <= 10; step++)
                reader.Window.TouchMove(finger, at + (end - at) * step / 10);
            reader.SettleScroll();
            Assert.Equal(150, rail.ThumbChapter);
            Assert.Equal(1, rail.HeldProgress);
            AssertGrownClearOfTheFinger(rail);
            // The floating chapter bar paints over the rail, so the big thumb has to stop above it.
            var bar = reader.Main.FindByName<Control>("FloatingToolbar")!.RectIn(reader.Window);
            var big = rail.DrawnThumbRect.Translate(rail.RectIn(reader.Window).Position);
            Assert.False(big.Intersects(bar), $"thumb {big} is under the bar {bar}");
            reader.Window.Screenshot("chapter-rail-held-bottom");

            reader.Window.TouchEnd(finger, end);
            WaitForHeldSize(reader, 0);
        });
    }

    [Fact]
    public async Task Losing_The_Touch_Shrinks_The_Thumb()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 74);
            RevealByScrolling(reader);
            IPointer? pointer = null;
            reader.Window.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer,
                handledEventsToo: true);

            reader.Window.TouchBegin(OnThumb(reader));
            WaitForHeldSize(reader, 1);
            pointer!.Capture(null); // what a cancelled touch does: capture goes, no release follows

            WaitForHeldSize(reader, 0);
            reader.LeaveRail();
            reader.WaitForFade();
        });
    }

    [Fact]
    public async Task A_Mouse_Drag_Does_Not_Grow_The_Thumb()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 1);
            reader.Drag(0.5, () =>
            {
                reader.SettleScroll();
                Assert.Equal(0, reader.Rail.HeldProgress);
                Assert.Equal(reader.Rail.ThumbRect, reader.Rail.DrawnThumbRect);
            });
        });
    }

    [Fact]
    public async Task Where_The_Track_Takes_No_Input_A_Finger_On_It_Scrolls_The_Text()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 74);
            var rail = reader.Rail;
            rail.TrackTakesInput = false; // as on a phone
            RevealByScrolling(reader);

            var thumb = rail.ThumbRect;
            var trackX = rail.Bounds.Width - ChapterScrollRail.TrackWidth / 2;
            var awayFromThumb = thumb.Center.Y > rail.Bounds.Height / 2 ? 200 : rail.Bounds.Height - 200;
            Assert.NotSame(rail, reader.Window.InputHitTest(reader.InWindow(trackX, awayFromThumb)));
            Assert.Same(rail, reader.Window.InputHitTest(reader.InWindow(thumb.Left + 4, thumb.Center.Y)));

            var offset = reader.Scroll.Offset.Y;
            TouchDrag(reader, reader.InWindow(trackX, awayFromThumb), -100);

            // A pan takes the text with the finger (a thumb drag upwards would go back through the book).
            // How far the coast then carries it depends on timing.
            Assert.True(reader.Scroll.Offset.Y > offset + 50, "the finger should have panned the text");
            Assert.InRange(rail.ThumbChapter, 74, 76);
        });
    }

    [Fact]
    public async Task With_One_Chapter_Loaded_It_Is_A_Plain_Scrollbar_Over_That_Chapter()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 119, infiniteScroll: false);
            try
            {
                var rail = reader.Rail;
                reader.HoverTrack();
                Assert.True(rail.IsPlain);

                // Sized like any scrollbar thumb: the share of the content that is on screen.
                var share = reader.Scroll.Viewport.Height / reader.Scroll.Extent.Height;
                Assert.InRange(rail.ThumbRect.Height, 40, Math.Max(40, share * rail.Bounds.Height) + 1);
                Assert.InRange(rail.ThumbRect.Width, 4, 8);
                Assert.InRange(rail.ThumbFraction, 0, 0.01);
                reader.Window.Screenshot("plain-scrollbar-top");

                reader.Drag(0.5);
                Assert.InRange(rail.ThumbFraction, 0.49, 0.51);
                Assert.InRange(reader.Scroll.Offset.Y / ScrollableHeight(reader), 0.49, 0.51);
                reader.Window.Screenshot("plain-scrollbar-middle");

                reader.Drag(1);
                Assert.InRange(reader.Scroll.Offset.Y, ScrollableHeight(reader) - 2, ScrollableHeight(reader) + 2);
                var header = (TextBlock)reader.Window.FindByName<Button>("HeaderLookupButton")!.Content!;
                Assert.StartsWith("Psalms 119:", header.Text);
                Assert.NotEqual("Psalms 119:1", header.Text);
            }
            finally
            {
                ((ScriptureViewModel)reader.Main.DataContext!).AppVM.IsInfiniteScrollEnabled = true;
            }

            reader.SettleScroll();
            Assert.False(reader.Rail.IsPlain, "infinity scroll back on restores the chapter rail");
            Assert.Equal(119, reader.Rail.ThumbChapter);
        });
    }

    [Fact]
    public async Task A_Chapter_That_Fits_The_Screen_Has_No_Plain_Thumb()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var reader = Open("Psalms", 117, infiniteScroll: false);
            try
            {
                reader.HoverTrack();
                Assert.Equal(0, reader.Rail.ThumbRect.Height);
                reader.Window.Screenshot("plain-scrollbar-short-chapter");
            }
            finally
            {
                ((ScriptureViewModel)reader.Main.DataContext!).AppVM.IsInfiniteScrollEnabled = true;
            }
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
