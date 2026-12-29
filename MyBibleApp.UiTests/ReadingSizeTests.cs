using Avalonia.Controls;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;
using static MyBibleApp.UiTests.Support.ReaderTestActions;

namespace MyBibleApp.UiTests;

/// <summary>Changing the text size and line spacing from the app menu.</summary>
public class ReadingSizeTests
{
    private static Task Ui(Action body) => HeadlessSession.RunAsync(() =>
    {
        body();
        return Task.CompletedTask;
    });

    private static (MainWindow Window, MainView Main) Open(bool resetState = true)
    {
        var window = UiTestHelpers.OpenMainWindow(390, 844, resetState);
        var main = window.FindByName<MainView>("MainView")!;
        Assert.True(UiTestHelpers.WaitUntil(() => Blocks(main).Any(b => b.Bounds.Height > 0)), "no chapter ever loaded");
        return (window, main);
    }

    private static ListBox List(MainView main) => main.FindByName<ListBox>("ParagraphList")!;

    private static List<ScriptureTextBlock> Blocks(MainView main) =>
        List(main).GetVisualDescendants().OfType<ScriptureTextBlock>().ToList();

    private static (double Size, double LineHeight) Shown(MainView main) =>
        (List(main).GetValue(ScriptureTextBlock.ReadingSizeProperty),
            List(main).GetValue(ScriptureTextBlock.ReadingLineHeightProperty));

    /// <summary>The distance between the first two lines of some wrapped prose.</summary>
    private static double LinePitch(MainView main)
    {
        var lines = Blocks(main)
            .First(b => b.Paragraph is { Kind: TypographyKind.Prose, ChapterDropCap: null } && b.Layout?.Lines.Count > 1)
            .Layout!.Lines;
        return lines[1].Origin.Y - lines[0].Origin.Y;
    }

    private static void OpenMenu(Window window)
    {
        window.Click(window.FindByName<Button>("AppMenuButton")!);
        Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<Button>("TextLargerButton") != null, 5000),
            "the size buttons never appeared in the app menu");
    }

    private static void CloseMenu(Window window)
    {
        window.FindByName<Button>("AppMenuButton")!.Flyout!.Hide();
        UiTestHelpers.Settle();
    }

    private static void Tap(Window window, string name, int times = 1)
    {
        for (var i = 0; i < times; i++)
        {
            window.Click(window.FindByName<Button>(name)!);
            UiTestHelpers.Settle();
        }
    }

    private static string? Text(Window window, string name) => window.FindByName<TextBlock>(name)!.Text;

    private static bool Enabled(Window window, string name) => window.FindByName<Button>(name)!.IsEnabled;

    [Fact]
    public Task Text_size_steps_to_both_ends() => Ui(() =>
    {
        var (window, main) = Open();
        OpenMenu(window);
        Assert.Equal("19", Text(window, "TextSizeValue"));
        UiTestHelpers.Screenshot(window, "text-size-menu");

        Tap(window, "TextLargerButton");
        Assert.Equal("21", Text(window, "TextSizeValue"));
        Assert.Equal((21d, 33d), Shown(main));
        Assert.Equal(33, LinePitch(main), 3);

        Tap(window, "TextLargerButton", ReadingTextSize.Sizes.Count);
        Assert.Equal("32", Text(window, "TextSizeValue"));
        Assert.False(Enabled(window, "TextLargerButton"));
        Assert.True(Enabled(window, "TextSmallerButton"));

        Tap(window, "TextSmallerButton", ReadingTextSize.Sizes.Count);
        Assert.Equal("14", Text(window, "TextSizeValue"));
        Assert.False(Enabled(window, "TextSmallerButton"));
        Assert.True(Enabled(window, "TextLargerButton"));
    });

    [Fact]
    public Task Line_spacing_steps_to_both_ends_and_leaves_the_text_size() => Ui(() =>
    {
        var (window, main) = Open();
        OpenMenu(window);
        Assert.Equal("1.58", Text(window, "LineSpacingValue"));
        Assert.Equal(30, LinePitch(main), 3);

        Tap(window, "SpacingLooserButton", ReadingTextSize.Spacings.Count);
        Assert.Equal((19d, 37d), Shown(main));
        Assert.Equal(37, LinePitch(main), 3);
        Assert.False(Enabled(window, "SpacingLooserButton"));

        Tap(window, "SpacingTighterButton", ReadingTextSize.Spacings.Count);
        Assert.Equal((19d, 25d), Shown(main));
        Assert.Equal(25, LinePitch(main), 3);
        Assert.False(Enabled(window, "SpacingTighterButton"));
    });

    [Fact]
    public Task Quick_changes_keep_the_verse() => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        var header = HeaderText(window);

        OpenMenu(window);
        for (var i = 0; i < 4; i++) window.Click(window.FindByName<Button>("TextLargerButton")!);
        UiTestHelpers.Settle();
        Assert.Equal(header, HeaderText(window));
        for (var i = 0; i < 4; i++) window.Click(window.FindByName<Button>("TextSmallerButton")!);
        UiTestHelpers.Settle();
        CloseMenu(window);

        Assert.Equal(header, HeaderText(window));
        Assert.Equal((19d, 30d), Shown(main));
    });

    [Fact]
    public Task Extremes_render() => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        var appVm = ((ScriptureViewModel)main.DataContext!).AppVM;

        foreach (var (size, spacing, name) in new[]
                 {
                     (32d, 1.95, "largest-loose"), (32d, 1.3, "largest-tight"),
                     (14d, 1.3, "smallest-tight"), (14d, 1.95, "smallest-loose")
                 })
        {
            (appVm.ReadingFontSize, appVm.ReadingLineSpacing) = (size, spacing);
            UiTestHelpers.Settle();
            UiTestHelpers.Screenshot(window, "text-size-" + name);
            Assert.Equal("John 3:1", HeaderText(window)); // two changes at once, with no time to settle between
        }
    });

    [Fact]
    public Task The_choice_survives_a_restart() => Ui(() =>
    {
        var (window, main) = Open();
        OpenMenu(window);
        Tap(window, "TextLargerButton", 2);
        Tap(window, "SpacingLooserButton");
        CloseMenu(window);
        var chosen = Shown(main);

        // The save runs in the background: wait until another view model can read it back.
        using (var probe = new AppViewModel())
        {
            Assert.True(UiTestHelpers.WaitUntil(() =>
            {
                _ = probe.LoadReadingTextSizeFromStorageAsync();
                return probe is { ReadingFontSize: 23, ReadingLineSpacing: 1.75 };
            }, 5000), "the size was never saved");
        }

        window.Close();
        (window, main) = Open(resetState: false);

        Assert.Equal(chosen, Shown(main));
        OpenMenu(window);
        Assert.Equal("23", Text(window, "TextSizeValue"));
        Assert.Equal("1.75", Text(window, "LineSpacingValue"));
    });

    [Fact]
    public Task Reset_goes_back_to_the_defaults_and_keeps_the_verse() => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);

        OpenMenu(window);
        Assert.False(Enabled(window, "ReadingSizeResetButton")); // nothing to reset
        Tap(window, "TextLargerButton", 3);
        Tap(window, "SpacingTighterButton");
        Tap(window, "ReadingSizeResetButton");

        Assert.Equal("19", Text(window, "TextSizeValue"));
        Assert.Equal("1.58", Text(window, "LineSpacingValue"));
        Assert.Equal((19d, 30d), Shown(main));
        Assert.False(Enabled(window, "ReadingSizeResetButton"));
        Assert.Equal("John 3:1", HeaderText(window));
    });

    [Fact]
    public Task With_a_journal_open_reset_takes_the_journals_size() => Ui(() =>
    {
        var (window, main) = Open();
        // 14 on 18: the line height is rounded, and must still come back to the 1.3 step.
        main.SetJournalLayout(JournalLayout.ForNewJournal("Literata", 14, 18));
        UiTestHelpers.Settle();

        OpenMenu(window);
        Assert.True(Enabled(window, "ReadingSizeResetButton"));
        Tap(window, "ReadingSizeResetButton");

        Assert.Equal("14", Text(window, "TextSizeValue"));
        Assert.Equal("1.3", Text(window, "LineSpacingValue"));
        Assert.Equal((14d, 18d), Shown(main));
        Assert.False(Enabled(window, "ReadingSizeResetButton"));
        CloseMenu(window);

        main.SetJournalLayout(null); // the reader goes on in the size it was reset to
        UiTestHelpers.Settle();
        Assert.Equal((14d, 18d), Shown(main));
        OpenMenu(window);
        Assert.True(Enabled(window, "ReadingSizeResetButton")); // back to the app's defaults from here
        Tap(window, "ReadingSizeResetButton");
        Assert.Equal((19d, 30d), Shown(main));
    });

    [Fact]
    public Task A_journal_keeps_its_own_size() => Ui(() =>
    {
        var (window, main) = Open();
        main.SetJournalLayout(JournalLayout.ForNewJournal("Literata", 17, 25));
        UiTestHelpers.Settle();

        OpenMenu(window);
        Tap(window, "TextLargerButton");
        Assert.Equal("21", Text(window, "TextSizeValue")); // the choice the reader will go back to
        Assert.Equal((17d, 25d), Shown(main));
        CloseMenu(window);

        main.SetJournalLayout(null);
        UiTestHelpers.Settle();
        Assert.Equal((21d, 33d), Shown(main));
    });
}
