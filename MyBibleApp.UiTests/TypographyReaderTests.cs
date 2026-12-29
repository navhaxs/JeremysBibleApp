using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Helpers;
using MyBibleApp.Models;
using MyBibleApp.Services;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;
using static MyBibleApp.UiTests.Support.ReaderTestActions;

namespace MyBibleApp.UiTests;

/// <summary>Layout engine v5 in the real reader, and the switch between it and the layouts of older journals.</summary>
public class TypographyReaderTests
{
    [Theory]
    [InlineData(5, true, 390, 40, 64)]
    [InlineData(5, true, 1280, 40, 64)]
    [InlineData(5, false, 390, 24, 32)]
    [InlineData(5, false, 499, 24, 32)]
    [InlineData(5, false, 500, 40, 64)]
    [InlineData(5, false, 1280, 40, 64)]
    [InlineData(4, false, 390, 24, 32)]
    [InlineData(4, false, 1280, 24, 64)]
    [InlineData(1, true, 390, 24, 32)]
    [InlineData(1, true, 1280, 24, 64)]
    public void Margins(int version, bool journal, double width, double left, double gutter) =>
        Assert.Equal((left, gutter), ReadingMargins.For(version, journal, width));

    private static (MainWindow Window, MainView Main) Open(double width = 390, double height = 844)
    {
        var window = UiTestHelpers.OpenMainWindow(390, 844);
        var main = window.FindByName<MainView>("MainView")!;
        Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) == "Genesis 1:1"
            && Realized(main).Any(x => x.Item.Bounds.Height > 0)), "default chapter never loaded");
        Resize(window, width, height);
        return (window, main);
    }

    // GoTo only works at phone width, so wide tests navigate first.
    private static void Resize(Window window, double width, double height)
    {
        (window.Width, window.Height) = (width, height);
        UiTestHelpers.Settle();
    }

    private static ListBox List(MainView main) => main.FindByName<ListBox>("ParagraphList")!;

    private static ScrollViewer SidewaysScroller(MainView main) => main.FindByName<ScrollViewer>("ContentHScrollContainer")!;

    private static List<ScriptureTextBlock> Blocks(MainView main) =>
        List(main).GetVisualDescendants().OfType<ScriptureTextBlock>().ToList();

    private static List<BibleParagraph> Paragraphs(MainView main, int chapter) =>
        List(main).Items.Cast<BibleParagraph>().Where(p => p.StartChapter == chapter).ToList();

    private static ScriptureTextBlock Block(MainView main, Func<BibleParagraph, bool> which) =>
        Blocks(main).First(b => b.Paragraph is { } p && which(p));

    private static BibleParagraph TopParagraph(MainView main) =>
        Realized(main).Where(x => x.Item.TranslatePoint(default, List(main))!.Value.Y + x.Item.Bounds.Height > 3)
            .MinBy(x => x.Item.TranslatePoint(default, List(main))!.Value.Y).Para;

    private static void GoToVerse(MainView main, int chapter, int verse)
    {
        var jump = main.NavigateToVerseAsync(chapter, verse);
        Assert.True(UiTestHelpers.WaitUntil(() => jump.IsCompleted));
        UiTestHelpers.Settle();
    }

    private static Task Ui(Action body) => HeadlessSession.RunAsync(() =>
    {
        body();
        return Task.CompletedTask;
    });

    // ── The reader without a journal ─────────────────────────────────────────

    [Fact]
    public Task Fresh_reader_uses_version_5() => Ui(() =>
    {
        var (window, main) = Open();
        Assert.All(Blocks(main), b => Assert.Equal(ReadingFont.Default.Family, List(main).FontFamily));
        Assert.Equal(Realized(main).Count(), Blocks(main).Count);
        Assert.NotEmpty(Blocks(main));

        GoTo(window, main, "Psalms", 25);

        var psalm = Paragraphs(main, 25);
        Assert.Equal(TypographyKind.SectionHeading, psalm[0].Kind);
        Assert.Equal(25, psalm.Single(p => p.Kind == TypographyKind.Superscription).ChapterDropCap);
        Assert.Same(psalm[0], TopParagraph(main));

        var list = List(main).RectIn(window);
        var block = Block(main, p => p.StartChapter == 25);
        Assert.Equal(list.X + 24, block.RectIn(window).X, 0.5);
        Assert.Equal(32, block.GutterWidth);
        Assert.Equal(list.Right, block.RectIn(window).Right, 0.5);
        window.Screenshot("typography-psalm-phone");
    });

    [Fact]
    public Task Wide_reader_has_wider_margins() => Ui(() =>
    {
        var (window, main) = Open(1280, 800);

        var block = Blocks(main)[0];
        Assert.Equal(List(main).RectIn(window).X + 40, block.RectIn(window).X, 0.5);
        Assert.Equal(64, block.GutterWidth);
        window.Screenshot("typography-book-start-desktop");
    });

    [Fact]
    public Task Book_opens_with_the_picker_name() => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "Psalms", 1);

        var first = Paragraphs(main, 1)[0];
        Assert.Equal(TypographyKind.BookTitle, first.Kind);
        Assert.Equal("Psalms", first.Text);
        window.Screenshot("typography-book-start-phone");
    });

    [Fact]
    public Task Theme_change_keeps_the_verse() => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        GoToVerse(main, 3, 16);
        var header = HeaderText(window);
        Assert.StartsWith("John 3:1", header);
        var top = TopParagraph(main);
        var before = Blocks(main).ToDictionary(b => b, b => b.Bounds.Height);
        var brush = Blocks(main)[0].TextBrush;

        UiTestHelpers.SetTheme(window, AppTheme.DarkBlack);

        Assert.Equal(header, HeaderText(window));
        Assert.Same(top, TopParagraph(main));
        Assert.NotEqual(brush, Blocks(main)[0].TextBrush);
        Assert.All(Blocks(main), b => Assert.Equal(before[b], b.Bounds.Height));
        UiTestHelpers.SetTheme(window, AppTheme.LightWhite);
    });

    [Fact]
    public Task Font_change_reflows_and_keeps_the_verse() => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        GoToVerse(main, 3, 16);
        var (header, top) = (HeaderText(window), TopParagraph(main));

        ((ScriptureViewModel)main.DataContext!).AppVM.SelectedReadingFontId = "eb-garamond";

        Assert.True(UiTestHelpers.WaitUntil(() => List(main).FontFamily == ReadingFont.GetById("eb-garamond").Family));
        Assert.Equal(header, HeaderText(window));
        Assert.Same(top, TopParagraph(main));
        Assert.All(Blocks(main), b => Assert.Equal(b.Layout!.Height, b.Bounds.Height, 0.01));
    });

    // ── Taps, in the reader's own pointer handling ───────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Reference_tap_opens_the_passage_and_a_drag_from_it_scrolls(bool touch) => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        var block = Block(main, p => p is { Kind: TypographyKind.CrossReference, StartChapter: 3 });
        block.BringIntoView();
        UiTestHelpers.Settle();
        var clicks = 0;
        main.CrossReferenceNavigationRequested += (_, _) => clicks++;
        var at = block.TranslatePoint(block.Layout!.Links[0].Bounds.Center, window)!.Value;
        var scroller = List(main).Find<ScrollViewer>()!;
        var offset = scroller.Offset.Y;

        void Gesture(Vector drag)
        {
            if (touch)
            {
                var finger = window.TouchBegin(at);
                for (var i = 1; i <= 10 && drag != default; i++) window.TouchMove(finger, at + drag * i / 10);
                window.TouchEnd(finger, at + drag);
            }
            else
            {
                window.MouseMove(at);
                window.MouseDown(at, MouseButton.Left);
                for (var i = 1; i <= 10 && drag != default; i++) window.MouseMove(at + drag * i / 10, RawInputModifiers.LeftMouseButton);
                window.MouseUp(at + drag, MouseButton.Left);
            }

            UiTestHelpers.Settle();
        }

        Gesture(new Vector(0, -60));
        Assert.True(scroller.Offset.Y > offset + 30, "dragging from a reference should scroll");
        Assert.Equal(0, clicks);

        window.TouchEnd(window.TouchBegin(new Point(5, 400)), new Point(5, 400)); // a touch stops the coast
        scroller.Offset = scroller.Offset.WithY(offset);
        UiTestHelpers.Settle();
        Gesture(default);
        Assert.Equal(1, clicks);
    });

    // ── Journals ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(4)]
    [InlineData(2)]
    public Task Old_journal_is_untouched(int version) => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        GoToVerse(main, 3, 16);
        var header = HeaderText(window);

        main.SetJournalLayout(new JournalLayout { LayoutEngineVersion = version, FontFamily = "Inter", TextColumnWidthDip = 600 });
        Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) == header && Realized(main).Any()));

        Assert.Empty(Blocks(main));
        Assert.All(Realized(main), x => Assert.Equal(TypographyKind.None, x.Para.Kind));
        Assert.Equal("Inter", List(main).FontFamily.Name);
        Assert.Equal(24, List(main).Padding.Left);

        main.SetJournalLayout(null);
        Assert.True(UiTestHelpers.WaitUntil(() => Blocks(main).Count > 0 && HeaderText(window) == header));
        Assert.Equal(ReadingFont.Default.Family, List(main).FontFamily);
        Assert.Equal(3, TopParagraph(main).StartChapter);
    });

    [Fact] // a journal that names no font was drawn in the app's own, not in the reader's choice
    public Task Old_journal_without_a_font_does_not_take_the_readers_choice() => Ui(() =>
    {
        var (_, main) = Open();

        main.SetJournalLayout(new JournalLayout { LayoutEngineVersion = 4, TextColumnWidthDip = 600 });
        UiTestHelpers.Settle();

        Assert.Equal(main.FontFamily, List(main).FontFamily);
    });

    [Fact]
    public Task Version_5_journal_wraps_the_same_on_every_width() => Ui(() =>
    {
        var layout = JournalLayout.ForNewJournal("Literata");
        var rows = new List<List<(string Text, int Lines, double Height, double Width)>>();
        foreach (var (width, height) in new[] { (390.0, 844.0), (560.0, 800.0), (1280.0, 800.0) })
        {
            var (window, main) = Open();
            GoTo(window, main, "Psalms", 25);
            Resize(window, width, height);
            main.SetJournalLayout(layout);
            UiTestHelpers.Settle();

            Assert.Equal(ReadingFont.GetById("literata").Family, List(main).FontFamily);
            Assert.Equal(600, List(main).Bounds.Width, 0.01);
            rows.Add(Blocks(main).Where(b => b.Paragraph!.StartChapter == 25)
                .Select(b => (b.Paragraph!.Text, b.Layout!.Lines.Count, b.Bounds.Height, b.Bounds.Width)).ToList());
            Assert.Equal((40, 64.0, 560.0), ((int)List(main).Padding.Left, Blocks(main)[0].GutterWidth, Blocks(main)[0].Bounds.Width));
            window.Screenshot($"typography-journal-{width}");
            window.Close();
        }

        Assert.NotEmpty(rows[0]);
        Assert.Equal(rows[0], rows[1]);
        Assert.Equal(rows[0], rows[2]);
    });

    [Fact]
    public Task Version_5_journal_in_a_narrow_window_scrolls_sideways_from_its_left_edge() => Ui(() =>
    {
        var (window, main) = Open();
        main.SetJournalLayout(JournalLayout.ForNewJournal("Literata"));
        UiTestHelpers.Settle();
        var scroller = SidewaysScroller(main);

        Assert.Equal(600, scroller.Extent.Width, 0.5);
        Assert.Equal(0, scroller.Offset.X);
        Assert.Equal(scroller.RectIn(window).X, List(main).RectIn(window).X, 0.5);

        main.SetJournalLayout(null);
        UiTestHelpers.Settle();
        Assert.Equal(scroller.Viewport.Width, scroller.Extent.Width, 0.5);
        Assert.Equal(scroller.Viewport.Width, List(main).Bounds.Width, 0.5);

        // An older journal still shrinks with the window.
        main.SetJournalLayout(JournalLayout.ForNewJournal("Literata"));
        main.SetJournalLayout(new JournalLayout { LayoutEngineVersion = 4, FontFamily = "Inter", TextColumnWidthDip = 600 });
        UiTestHelpers.Settle();
        Assert.Equal(scroller.Viewport.Width, List(main).Bounds.Width, 0.5);
    });

    [Fact] // phones and tablets place the column at the left of a wide area that is panned by touch
    public Task Version_5_journal_keeps_its_width_on_a_phone() => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "Psalms", 25);
        Environment.SetEnvironmentVariable("ANDROID_RUNTIME", "1"); // after navigating: booting with it breaks GoTo
        try
        {
            main.SetJournalLayout(JournalLayout.ForNewJournal("Literata"));
            UiTestHelpers.Settle();

            Assert.Equal(600, List(main).Bounds.Width, 0.01);
            Assert.Equal((40.0, 64.0, 560.0), (List(main).Padding.Left, Blocks(main)[0].GutterWidth, Blocks(main)[0].Bounds.Width));
            Assert.Equal(0, List(main).TranslatePoint(default, SidewaysScroller(main))!.Value.X, 0.5); // home pan puts the list at the left edge; spare room is on the right
            window.Screenshot("typography-journal-phone-app");
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANDROID_RUNTIME", null);
        }
    });

    [Fact]
    public Task Font_choice_leaves_a_journal_alone() => Ui(() =>
    {
        var (_, main) = Open();
        main.SetJournalLayout(JournalLayout.ForNewJournal("Literata"));
        UiTestHelpers.Settle();

        ((ScriptureViewModel)main.DataContext!).AppVM.SelectedReadingFontId = "inter";
        UiTestHelpers.Settle();
        Assert.Equal(ReadingFont.GetById("literata").Family, List(main).FontFamily);

        main.SetJournalLayout(null);
        UiTestHelpers.Settle();
        Assert.Equal(ReadingFont.GetById("inter").Family, List(main).FontFamily);
    });

    [Fact] // ink loaded over the version 5 list would be resolved against it, and seen in the wrong place
    public Task Opening_an_old_journal_lays_it_out_before_its_ink() => HeadlessSession.RunAsync(async () =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        var store = AppJournalStore();
        var journal = (await store.CreateJournalAsync(new JournalCreateRequest
        {
            Name = "Old ink",
            BookCode = "JHN",
            StartChapter = 3,
            EndChapter = 3,
            Layout = new JournalLayout { LayoutEngineVersion = 4, FontFamily = "Inter", TextColumnWidthDip = 600 }
        })).Value!;
        await store.SaveAllInkStrokesAsync(journal.Id,
        [
            new JournalInkStroke
            {
                Id = "old", Color = "#FF000000", StrokeWidth = 2, BookCode = "JHN", ChapterNumber = 3,
                AnchorChapter = 3, AnchorParagraphIndex = 1, Points = [new StrokePoint(10, 10), new StrokePoint(60, 10)]
            }
        ]);

        var overlay = main.FindByName<InkOverlayCanvas>("InkOverlay")!;
        var label = main.FindByName<TextBlock>("ActiveJournalLabel")!;
        var seen = new List<(bool Inked, bool Version5)>();
        label.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty && label.Text == journal.Name)
                seen.Add((overlay.GetStrokeContentXExtent() != null,
                    List(main).Items.Cast<BibleParagraph>().Any(p => p.Kind != TypographyKind.None)));
        };
        var shell = window.Find<AppShellView>()!;
        typeof(AppShellView).GetMethod("OnJournalActivated", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(shell, [null, journal.Id]);

        Assert.True(UiTestHelpers.WaitUntil(() => seen.Count > 0), "journal never opened");
        Assert.Equal([(true, false)], seen);
    });

    [Fact] // draw without a journal, then save: the journal records the chosen font and the ink stays on its paragraph
    public Task Saving_scratch_ink_makes_a_version_5_journal() => HeadlessSession.RunAsync(async () =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        var vm = (ScriptureViewModel)main.DataContext!;
        vm.AppVM.SelectedReadingFontId = "literata";
        await Task.Delay(300); // the paragraph position cache is refreshed at most every 100ms
        main.FindByName<ToggleButton>("AnnotationToggle")!.IsChecked = true;
        main.FindByName<ToggleButton>("PointerModeButton")!.IsChecked = true;
        UiTestHelpers.Settle();
        var drawnOn = Block(main, p => p is { StartChapter: 3, Kind: TypographyKind.Prose });
        var at = drawnOn.TranslatePoint(new Point(80, 40), window)!.Value;
        InkStrokeEventArgs? stroke = null;
        main.StrokeCompleted += (_, e) => stroke = e;

        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        for (var i = 1; i <= 10; i++) window.MouseMove(at + new Vector(8 * i, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(at + new Vector(80, 0), MouseButton.Left);
        UiTestHelpers.Settle();

        Assert.NotNull(stroke);
        Assert.Equal(3, stroke!.AnchorChapter);
        Assert.Same(drawnOn.Paragraph, Paragraphs(main, 3)[stroke.AnchorParagraphIndex]);

        // The app's journal store keeps what earlier tests saved in memory, so look only for what this save adds.
        var earlier = (await AppJournalStore().GetAllJournalsAsync()).Select(j => j.Id).ToHashSet();
        var shell = window.Find<AppShellView>()!;
        typeof(AppShellView).GetMethod("OnSaveAsJournalRequested", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(shell, [null, EventArgs.Empty]);
        var label = main.FindByName<TextBlock>("ActiveJournalLabel")!;
        Assert.True(UiTestHelpers.WaitUntil(() => label.Text?.StartsWith("Journal ") == true), "journal never saved");
        await Task.Delay(300);
        UiTestHelpers.Settle();

        var saved = Assert.Single(await AppJournalStore().GetAllJournalsAsync(), j => !earlier.Contains(j.Id));
        Assert.Equal(("Literata", 5, 600.0), (saved.Layout.FontFamily, saved.Layout.LayoutEngineVersion, saved.Layout.TextColumnWidthDip));
        Assert.Single(await AppJournalStore().GetInkStrokesAsync(saved.Id, "JHN", 3));
        Assert.Equal(560, Block(main, p => ReferenceEquals(p, drawnOn.Paragraph)).Bounds.Width);
        window.Screenshot("typography-journal-from-scratch-ink");
    });
}
