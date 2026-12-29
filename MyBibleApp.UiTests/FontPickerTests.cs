using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;
using static MyBibleApp.UiTests.Support.ReaderTestActions;

namespace MyBibleApp.UiTests;

/// <summary>Picking the reading font from the app menu.</summary>
public class FontPickerTests
{
    private static readonly FontFamily Literata = ReadingFont.GetById("literata").Family;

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

    private static void OpenMenu(Window window)
    {
        window.Click(window.FindByName<Button>("AppMenuButton")!);
        Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<WrapPanel>("ReadingFontPanel") != null, 5000),
            "the font buttons never appeared in the app menu");
    }

    private static void CloseMenu(Window window)
    {
        window.FindByName<Button>("AppMenuButton")!.Flyout!.Hide();
        UiTestHelpers.Settle();
    }

    private static List<Button> FontButtons(Window window) =>
        window.FindByName<WrapPanel>("ReadingFontPanel")!.Children.OfType<Button>().ToList();

    /// <summary>The ids of the buttons drawn as selected.</summary>
    private static List<string> Outlined(Window window) => FontButtons(window)
        .Where(b => b.BorderBrush is ISolidColorBrush brush && brush.Color == Color.Parse("#0078D7"))
        .Select(b => (string)b.Tag!)
        .ToList();

    private static void PickFont(Window window, string id)
    {
        OpenMenu(window);
        window.Click(FontButtons(window).Single(b => b.Tag as string == id));
        CloseMenu(window);
    }

    [Fact]
    public Task The_menu_offers_every_font_in_its_own_face() => Ui(() =>
    {
        var (window, _) = Open();

        OpenMenu(window);

        var buttons = FontButtons(window);
        Assert.Equal(ReadingFont.All.Select(f => (object)f.Id), buttons.Select(b => b.Tag));
        Assert.All(buttons.Zip(ReadingFont.All), pair =>
        {
            var label = pair.First.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.Equal((pair.Second.Label, pair.Second.Family), (label.Text, label.FontFamily));
        });
        Assert.Equal([ReadingFont.Default.Id], Outlined(window));
    });

    [Fact]
    public Task Picking_a_font_changes_the_reader_and_keeps_the_verse() => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        var header = HeaderText(window);
        var layouts = Blocks(main).Select(b => b.Layout!).ToList();

        PickFont(window, "literata");

        Assert.Equal(Literata, List(main).FontFamily);
        Assert.NotEmpty(Blocks(main));
        Assert.All(Blocks(main), b => Assert.DoesNotContain(b.Layout!, layouts));
        Assert.Equal(header, HeaderText(window));
        OpenMenu(window);
        Assert.Equal(["literata"], Outlined(window));
    });

    [Fact]
    public Task Font_choice_survives_a_restart() => Ui(() =>
    {
        var (window, main) = Open();
        GoTo(window, main, "John", 3);
        PickFont(window, "literata");

        // The save runs in the background: wait until another view model can read it back.
        using (var probe = new AppViewModel())
        {
            Assert.True(UiTestHelpers.WaitUntil(() =>
            {
                _ = probe.LoadReadingFontFromStorageAsync();
                return probe.SelectedReadingFontId == "literata";
            }, 5000), "the font choice was never saved");
        }

        window.Close();
        (window, main) = Open(resetState: false);

        Assert.Equal(Literata, List(main).FontFamily);
        OpenMenu(window);
        Assert.Equal(["literata"], Outlined(window));
    });

    [Fact]
    public Task All_tabs_use_it() => Ui(() =>
    {
        var (window, main) = Open();
        (window.Width, window.Height) = (1280, 800); // the tab sidebar needs a wide window
        UiTestHelpers.Settle();
        var tabs = window.FindByName<StackPanel>("TabButtonsHost")!;
        var first = main.DataContext;
        window.Click(window.FindByName<Button>("AddTabButton")!);
        Assert.True(UiTestHelpers.WaitUntil(() => tabs.Children.Count == 2 && !ReferenceEquals(main.DataContext, first)),
            "second tab never opened");

        PickFont(window, "literata");
        Assert.Equal(Literata, List(main).FontFamily);

        window.Click((Button)tabs.Children[0]);
        Assert.True(UiTestHelpers.WaitUntil(() => ReferenceEquals(main.DataContext, first) && Blocks(main).Count > 0),
            "first tab never came back");
        Assert.Equal(Literata, List(main).FontFamily);
    });

    [Fact]
    public Task Picking_with_a_journal_active_leaves_the_journal_font() => Ui(() =>
    {
        var (window, main) = Open();
        main.SetJournalLayout(JournalLayout.ForNewJournal("Literata"));
        UiTestHelpers.Settle();

        PickFont(window, "inter");

        Assert.Equal(Literata, List(main).FontFamily);
        OpenMenu(window); // the menu still shows the choice the reader will go back to
        Assert.Equal(["inter"], Outlined(window));
        CloseMenu(window);

        main.SetJournalLayout(null);
        UiTestHelpers.Settle();
        Assert.Equal(ReadingFont.GetById("inter").Family, List(main).FontFamily);
    });
}
