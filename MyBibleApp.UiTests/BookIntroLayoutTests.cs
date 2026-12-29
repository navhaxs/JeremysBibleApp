using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using MyBibleApp.Models;
using MyBibleApp.Services;
using MyBibleApp.Services.Sync;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;
using static MyBibleApp.UiTests.Support.ReaderTestActions;

namespace MyBibleApp.UiTests;

/// <summary>
/// Layout engine v4: a book introduction is shown as front matter (title, heading, text, small copyright line) ahead
/// of chapter 1. Journals saved under v1-v3 keep the list they were drawn on.
/// </summary>
public class BookIntroLayoutTests
{
    private const string Copyright = "Copyright © 2000 by Example Publisher";

    /// <summary>
    /// The cached text has no introductions, so add an invented one to Jonah in this run's cache copy until disposed.
    /// (Jonah is used by no other test, so nothing else sees the edit.)
    /// </summary>
    private sealed class JonahWithIntroduction : IDisposable
    {
        private const string FirstChapter = "<chapter number=\"1\"";
        private const string FrontMatter =
            "<para style=\"rem\">" + Copyright + "</para>" +
            "<para style=\"imt\">Introduction</para>" +
            "<para style=\"im\">This invented introduction is long enough to wrap over several lines on a phone, " +
            "so that its left edge and spacing can be compared with the lines around it.</para>" +
            "<para style=\"ili1\">: First, an invented list entry that also wraps onto a second line.</para>" +
            "<para style=\"ie\" />";

        private readonly string _path = Path.Combine(AppPaths.UsxCacheDirectory, "jon.usx");
        private readonly string _original;

        public JonahWithIntroduction()
        {
            _original = File.ReadAllText(_path);
            Assert.Contains(FirstChapter, _original);
            File.WriteAllText(_path, _original.Replace(FirstChapter, FrontMatter + FirstChapter));
        }

        public void Dispose() => File.WriteAllText(_path, _original);
    }

    private static (MainWindow Window, MainView Main) Open()
    {
        var window = UiTestHelpers.OpenMainWindow(390, 844);
        var main = window.FindByName<MainView>("MainView")!;
        Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) is { Length: > 0 } t && t != "Bible content unavailable"));
        return (window, main);
    }

    /// <summary>Realized rows from top to bottom (the visual tree order is not the list order).</summary>
    private static List<(ListBoxItem Item, BibleParagraph Para)> Rows(Window window, MainView main) =>
        Realized(main).Where(x => x.Item.Bounds.Height > 0).OrderBy(x => x.Item.RectIn(window).Y).ToList();

    private static TextBlock TextOf((ListBoxItem Item, BibleParagraph Para) row) =>
        row.Item.Find<TextBlock>(t => t.IsEffectivelyVisible && t.Text == row.Para.Text)
        ?? throw new InvalidOperationException($"no visible text for '{row.Para.Text}'");

    /// <summary>WCAG contrast ratio of a text brush against the page background.</summary>
    private static double Contrast(Window window, IBrush? text)
    {
        Assert.True(window.TryFindResource("ThemeBackgroundBrush", window.ActualThemeVariant, out var page), "no page brush");

        static double Luminance(Color c)
        {
            static double Channel(byte v) => v <= 10 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }

        var a = Luminance(Assert.IsAssignableFrom<ISolidColorBrush>(text).Color);
        var b = Luminance(Assert.IsAssignableFrom<ISolidColorBrush>(page).Color);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    [Fact]
    public async Task Intro_Shows_As_Front_Matter()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            using var _ = new JonahWithIntroduction();
            var (window, main) = Open();
            GoTo(window, main, "Jonah", 1);

            var rows = Rows(window, main);
            Assert.Equal(new[] { FrontMatterKind.Title, FrontMatterKind.Heading, FrontMatterKind.None, FrontMatterKind.None,
                FrontMatterKind.Copyright }, rows.Take(5).Select(r => r.Para.FrontMatter));
            Assert.Equal("Jonah", rows[0].Para.Text);
            Assert.Equal("Introduction", rows[1].Para.Text);
            Assert.StartsWith("• First,", rows[3].Para.Text);
            Assert.Equal(Copyright, rows[4].Para.Text);
            window.Screenshot("intro-front-matter");

            var introLeft = TextOf(rows[2]).RectIn(window).X;
            foreach (var i in new[] { 0, 1, 4 })
                Assert.Equal(introLeft, TextOf(rows[i]).RectIn(window).X, 0.5);
            // Same text column as ordinary paragraphs: the right gutter is 32 on a phone.
            var list = main.FindByName<ListBox>("ParagraphList")!.RectIn(window);
            Assert.Equal(list.Right - 32, TextOf(rows[2]).RectIn(window).Right, 0.5);

            Assert.Equal(30, TextOf(rows[0]).FontSize);
            Assert.Equal(13, TextOf(rows[4]).FontSize);
            Assert.Equal(FontStyle.Normal, TextOf(rows[4]).FontStyle);

            var numbers = rows.Where(r => r.Para.StartChapter == 1)
                .Select(r => r.Item.Find<TextBlock>(t => t.FontSize == 44 && t.IsEffectivelyVisible))
                .Where(t => t is not null).ToList();
            var number = Assert.Single(numbers)!;
            Assert.True(number.RectIn(window).Top >= TextOf(rows[4]).RectIn(window).Bottom,
                "chapter number should come after the introduction");

            foreach (var theme in AppTheme.All)
            {
                UiTestHelpers.SetTheme(window, theme);
                window.Screenshot($"intro-front-matter-{theme.Id}");

                // Grey: quieter than the text, but still readable against the page.
                var copyright = Contrast(window, TextOf(Rows(window, main)[4]).Foreground);
                var body = Contrast(window, TextOf(Rows(window, main)[2]).Foreground);
                // Warm's softer text leaves less room below it; the line is also set apart by its small size.
                var margin = theme == AppTheme.LightWarm ? 0.5 : 1;
                Assert.True(copyright >= 4.5 && copyright < body - margin,
                    $"{theme.Id}: copyright contrast {copyright:F1} should be at least 4.5 and below the text's {body:F1}");
            }
            UiTestHelpers.SetTheme(window, AppTheme.LightWhite);
            await Task.CompletedTask;
        });
    }

    // ── journals ─────────────────────────────────────────────────────────────

    private static void UseJournal(MainView main, int? version)
    {
        main.SetJournalLayout(version is { } v
            ? new JournalLayout { LayoutEngineVersion = v, TextColumnWidthDip = 360 }
            : null);
        UiTestHelpers.Settle();
    }

    /// <summary>The chapter of the topmost row on screen.</summary>
    private static int TopChapter(Window window, MainView main)
    {
        var top = main.FindByName<ListBox>("ParagraphList")!.RectIn(window).Top;
        return Rows(window, main).First(r => r.Item.RectIn(window).Bottom > top + 1).Para.StartChapter;
    }

    private static bool ShowsTitle(Window window, MainView main) =>
        Rows(window, main).Any(r => r.Para.IsBookTitle);

    [Fact]
    public async Task Version_3_Journal_Shows_Todays_Layout()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            using var _ = new JonahWithIntroduction();
            var (window, main) = Open();
            UseJournal(main, 3); // active before the book loads
            GoTo(window, main, "Jonah", 1);

            var rows = Rows(window, main);
            Assert.All(rows, r => Assert.Equal(FrontMatterKind.None, r.Para.FrontMatter));
            Assert.Equal(Copyright, rows[0].Para.Text);
            Assert.Equal(1, rows[0].Para.ChapterDropCap);
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Switching_Journals_Keeps_The_Chapter()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            using var _ = new JonahWithIntroduction();
            var (window, main) = Open();
            GoTo(window, main, "Jonah", 3);

            foreach (var version in new int?[] { 3, null })
            {
                UseJournal(main, version);
                Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) == "Jonah 3:1" && TopChapter(window, main) == 3, 5000),
                    $"journal {version?.ToString() ?? "none"}: header '{HeaderText(window)}', top chapter {TopChapter(window, main)}");
            }

            UseJournal(main, 3);
            GoTo(window, main, "Jonah", 1);
            Assert.False(ShowsTitle(window, main), "the list should have been swapped while chapter 3 was showing");
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Switching_At_Chapter_One_Swaps_The_Front_Matter()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            using var _ = new JonahWithIntroduction();
            var (window, main) = Open();
            GoTo(window, main, "Jonah", 1);
            Assert.True(ShowsTitle(window, main));

            UseJournal(main, 3);
            Assert.True(UiTestHelpers.WaitUntil(() => !ShowsTitle(window, main) && TopChapter(window, main) == 1, 5000),
                "version 3 journal should show today's list");

            UseJournal(main, null);
            Assert.True(UiTestHelpers.WaitUntil(() => ShowsTitle(window, main) && HeaderText(window) == "Jonah 1:1", 5000),
                "leaving the journal should bring the front matter back");
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Book_Without_Intro_Is_Not_Rebuilt()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var (window, main) = Open();
            GoTo(window, main, "John", 15);
            var before = Rows(window, main)
                .First(r => r.Para.StartChapter == 15 && r.Para.IsBodyText && !r.Para.IsPoetry && !r.Para.HasChapterDropCap).Para;

            UseJournal(main, 3);

            Assert.Contains(Rows(window, main), r => ReferenceEquals(r.Para, before));
            await Task.CompletedTask;
        });
    }

    [Fact] // the narrower journal column reflows the text even when the paragraph list stays the same
    public async Task Journal_Column_Width_Keeps_The_Chapter()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var (window, main) = Open();
            GoTo(window, main, "John", 15);

            foreach (var version in new int?[] { 3, null, 4, null })
            {
                UseJournal(main, version);
                Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) == "John 15:1" && TopChapter(window, main) == 15, 5000),
                    $"journal {version?.ToString() ?? "none"}: header '{HeaderText(window)}', top chapter {TopChapter(window, main)}");
            }
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Reapplying_The_Same_Layout_Does_Not_Move_The_Reader()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var (window, main) = Open();
            GoTo(window, main, "John", 15);
            var scroller = main.FindByName<ListBox>("ParagraphList")!.Find<ScrollViewer>()!;
            scroller.Offset = scroller.Offset.WithY(scroller.Offset.Y + 137);
            UiTestHelpers.Settle();
            var offset = scroller.Offset.Y;

            UseJournal(main, null);

            Assert.Equal(offset, scroller.Offset.Y, 0.5);
            await Task.CompletedTask;
        });
    }

    /// <summary>The journal store the app itself uses (its holder is internal to the app).</summary>
    private static IJournalStore AppJournalStore()
    {
        var holder = typeof(AppShellView).Assembly.GetType("MyBibleApp.Services.SharedSyncRuntime", throwOnError: true)!;
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic;
        var runtime = holder.GetProperty("Instance", any | BindingFlags.Static)!.GetValue(null)!;
        return (IJournalStore)holder.GetProperty("JournalStore", any | BindingFlags.Instance)!.GetValue(runtime)!;
    }

    [Fact]
    public async Task Tab_Without_A_Journal_Does_Not_Inherit_Another_Tabs_Layout()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            using var _ = new JonahWithIntroduction();
            var (window, main) = Open();
            GoTo(window, main, "Jonah", 1);

            var created = await AppJournalStore().CreateJournalAsync(new JournalCreateRequest
            {
                Name = "Older journal",
                BookCode = "JON",
                StartChapter = 1,
                StartVerse = 1,
                EndChapter = 4,
                EndVerse = 11,
                Layout = new JournalLayout { LayoutEngineVersion = 3, TextColumnWidthDip = 360 }
            });
            Assert.True(created.IsSuccess);
            // Activate it the way the journal list does.
            var shell = window.Find<AppShellView>()!;
            typeof(AppShellView).GetMethod("OnJournalActivated", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(shell, [null, created.Value!.Id]);
            Assert.True(UiTestHelpers.WaitUntil(() => !ShowsTitle(window, main)), "journal never applied");

            // The tab bar is hidden at phone width, so press "+" through its handler.
            var firstTab = main.DataContext;
            typeof(AppShellView).GetMethod("OnAddTabButtonClick", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(shell, [null, new RoutedEventArgs()]);
            // Wait for its first passage too: it loads in the background and would overwrite a navigation made before it.
            Assert.True(UiTestHelpers.WaitUntil(() => main.DataContext != firstTab
                && main.DataContext is ScriptureViewModel { Paragraphs.Count: > 0 }), "second tab never loaded");
            GoTo(window, main, "Jonah", 1);

            Assert.True(UiTestHelpers.WaitUntil(() => ShowsTitle(window, main), 5000),
                "a tab with no journal should use the current layout");
        });
    }
}
