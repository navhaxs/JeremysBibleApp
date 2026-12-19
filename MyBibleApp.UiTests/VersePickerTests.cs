using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using Xunit;

namespace MyBibleApp.UiTests;

public class VersePickerTests
{
    private static string? HeaderText(Window window) =>
        (window.FindByName<Button>("HeaderLookupButton")?.Content as TextBlock)?.Text;

    private static bool WaitForDefaultChapter(Window window) =>
        UiTestHelpers.WaitUntil(() => HeaderText(window) is { Length: > 0 } t && t != "Bible content unavailable");

    private static void OpenPicker(Window window)
    {
        var header = window.FindByName<Button>("HeaderLookupButton")!;
        window.Click(header);
        Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<ListBox>("LookupBooksList") != null),
            "lookup flyout content never appeared in the visual tree " +
            $"(window {window.Bounds.Width:F0}, main view {window.FindByName<MyBibleApp.Views.MainView>("MainView")?.Bounds.Width:F0}, " +
            $"compact overlay visible: {window.FindByName<Grid>("CompactLookupOverlay")?.IsVisible}, " +
            $"header flyout attached: {header.Flyout != null})");
    }

    [Fact]
    public async Task VersePicker_Opens_And_Lists_All_66_Books()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();
            Assert.True(WaitForDefaultChapter(window), "default chapter never loaded");

            OpenPicker(window);

            var books = window.FindByName<ListBox>("LookupBooksList")!;
            Assert.Equal(66, books.Items.Count);
            window.Screenshot("versepicker-open");
            window.Close();
            await Task.CompletedTask;
        });
    }

    // Tablets in portrait are wider than the phone breakpoint but narrower than the picker's natural 938dip, so the
    // dialog must shrink to the window rather than run off its right edge (hiding verses and the Go button).
    [Theory]
    [InlineData(800)]    // portrait tablet; the view is ~50dip narrower than the window, just over the 745 breakpoint
    [InlineData(1280)]   // desktop: unchanged, natural size
    public async Task VersePicker_Flyout_Fits_Inside_The_Window(double width)
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(width, 1100);
            Assert.True(WaitForDefaultChapter(window), "default chapter never loaded");
            OpenPicker(window);

            var verses = window.FindByName<ListBox>("LookupVersesList")!;
            var chapters = window.FindByName<ListBox>("LookupChaptersList")!;
            var go = window.Find<Button>(b => b.IsEffectivelyVisible && b.Content as string == "Go")!;
            window.Screenshot($"versepicker-flyout-{width}");

            foreach (var (name, control) in new (string, Control)[] { ("chapters", chapters), ("verses", verses), ("Go", go) })
            {
                var r = control.RectIn(window);
                Assert.True(r.Left >= 0 && r.Right <= width, $"{name} spans {r.Left:F0}..{r.Right:F0}, outside the {width}dip window");
            }

            // Columns must still hold usable tiles: at least 3 across (tiles are 66dip pitch).
            Assert.True(verses.Bounds.Width >= 3 * 66, $"verse column only {verses.Bounds.Width:F0}dip wide");

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task VersePicker_Select_John_3_16_Go_Updates_Header()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();
            Assert.True(WaitForDefaultChapter(window), "default chapter never loaded");
            OpenPicker(window);

            var books = window.FindByName<ListBox>("LookupBooksList")!;
            var john = books.Items.OfType<ScriptureLookupBook>().Single(b => b.Name == "John");
            books.SelectedItem = john;
            UiTestHelpers.Settle();

            var chapters = window.FindByName<ListBox>("LookupChaptersList")!;
            Assert.True(UiTestHelpers.WaitUntil(() => chapters.Items.Count == 21), "John should offer 21 chapters");
            chapters.SelectedItem = chapters.Items.Cast<object>().Single(c => (int)c == 3);
            UiTestHelpers.Settle();

            var verses = window.FindByName<ListBox>("LookupVersesList")!;
            Assert.True(UiTestHelpers.WaitUntil(() => verses.Items.Count == 36), "John 3 should offer 36 verses");
            verses.SelectedItem = verses.Items.Cast<object>().Single(v => (int)v == 16);
            UiTestHelpers.Settle();
            window.Screenshot("versepicker-john-3-16-selected");

            var go = window.Find<Button>(b => b.IsEffectivelyVisible && b.Content as string == "Go");
            Assert.NotNull(go);
            window.Click(go!);

            Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) == "John 3:16"),
                $"header stayed '{HeaderText(window)}' after Go");
            window.Screenshot("versepicker-john-3-16");
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task VersePicker_On_Phone_Is_FullScreen_And_Steps_Book_Chapter_Verse()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            Assert.True(WaitForDefaultChapter(window), "default chapter never loaded");

            // Left part of the button: at phone width its centre runs under the neighbouring toolbar icons.
            var header = window.FindByName<Button>("HeaderLookupButton")!;
            var c = header.CentreIn(window);
            window.ClickAt(new Avalonia.Point(c.X - header.Bounds.Width / 2 + 40, c.Y));

            var overlay = window.FindByName<Grid>("CompactLookupOverlay")!;
            Assert.True(overlay.IsVisible, "full-screen picker should open on a phone-width window");
            Assert.Null(window.FindByName<ListBox>("LookupBooksList"));   // the flyout must not have opened
            Assert.True(overlay.Bounds.Width >= 390 && overlay.Bounds.Height >= 800, $"overlay is {overlay.Bounds.Size}, not full screen");

            var books = window.FindByName<ListBox>("CompactLookupBooksList")!;
            var chapters = window.FindByName<ListBox>("CompactLookupChaptersList")!;
            var verses = window.FindByName<ListBox>("CompactLookupVersesList")!;
            Assert.Equal(66, books.Items.Count);
            Assert.True(books.IsEffectivelyVisible && !chapters.IsEffectivelyVisible && !verses.IsEffectivelyVisible);
            window.Screenshot("versepicker-phone-book");

            // Tapping a book advances to chapters, tapping a chapter advances to verses.
            // The list is virtualized and opens at the top, so pick a book that is on screen from the start.
            Assert.True(UiTestHelpers.WaitUntil(() => books.Find<ListBoxItem>(i => i.DataContext is ScriptureLookupBook { Name: "Exodus" }) != null),
                "Exodus should be realized in the book list");
            window.Click(books.Find<ListBoxItem>(i => i.DataContext is ScriptureLookupBook { Name: "Exodus" })!);
            Assert.True(chapters.IsEffectivelyVisible && !books.IsEffectivelyVisible, "tapping a book should show chapters");
            Assert.True(UiTestHelpers.WaitUntil(() => chapters.Items.Count == 40), "Exodus should offer 40 chapters");
            // A new book resets the chapter to 1, which was already 1: the tile must still show as selected.
            Assert.True(UiTestHelpers.WaitUntil(() => chapters.SelectedItem is 1), "chapter 1 tile should be highlighted for the new book");
            window.Screenshot("versepicker-phone-chapter");

            window.Click(chapters.Find<ListBoxItem>(i => i.DataContext is int n && n == 3)!);
            Assert.True(verses.IsEffectivelyVisible && !chapters.IsEffectivelyVisible, "tapping a chapter should show verses");
            Assert.True(UiTestHelpers.WaitUntil(() => verses.Items.Count == 22), "Exodus 3 should offer 22 verses");
            Assert.True(UiTestHelpers.WaitUntil(() => verses.SelectedItem is 1), "verse 1 tile should be highlighted for the new chapter");

            window.Click(verses.Find<ListBoxItem>(i => i.DataContext is int n && n == 16)!);
            window.Screenshot("versepicker-phone-verse");

            window.Click(window.FindByName<Button>("CompactLookupGoButton")!);
            Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) == "Exodus 3:16"),
                $"header stayed '{HeaderText(window)}' after Go");
            Assert.False(overlay.IsVisible, "picker should close after Go");

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task VersePicker_On_Phone_Step_Tab_Labels_Are_Not_Clipped()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            // Narrower than a real phone (S24 is ~411dip) so a label that only just fits elsewhere fails here.
            var window = UiTestHelpers.OpenMainWindow(360, 800);
            Assert.True(WaitForDefaultChapter(window), "default chapter never loaded");

            var header = window.FindByName<Button>("HeaderLookupButton")!;
            var c = header.CentreIn(window);
            window.ClickAt(new Avalonia.Point(c.X - header.Bounds.Width / 2 + 40, c.Y));
            Assert.True(window.FindByName<Grid>("CompactLookupOverlay")!.IsVisible);
            window.Screenshot("versepicker-phone-narrow-tabs");

            foreach (var name in new[] { "CompactStepBook", "CompactStepChapter", "CompactStepVerse" })
            {
                var tab = window.FindByName<ToggleButton>(name)!;
                var label = tab.Find<TextBlock>(t => t.Classes.Contains("m3-step-label"))!;

                // Natural (unconstrained) width of the label vs. the width it was actually given.
                label.Measure(Avalonia.Size.Infinity);
                var natural = label.DesiredSize.Width;
                label.InvalidateMeasure();
                UiTestHelpers.Settle();

                Assert.True(label.Bounds.Width + 0.5 >= natural,
                    $"{name} label '{label.Text}' needs {natural:F1}dip but only got {label.Bounds.Width:F1}dip");
            }

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task VersePicker_On_Phone_Close_Button_Dismisses_Without_Navigating()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            Assert.True(WaitForDefaultChapter(window), "default chapter never loaded");
            var before = HeaderText(window);

            var header = window.FindByName<Button>("HeaderLookupButton")!;
            var c = header.CentreIn(window);
            window.ClickAt(new Avalonia.Point(c.X - header.Bounds.Width / 2 + 40, c.Y));
            var overlay = window.FindByName<Grid>("CompactLookupOverlay")!;
            Assert.True(overlay.IsVisible);

            window.Click(window.FindByName<Button>("CompactLookupCloseButton")!);
            Assert.False(overlay.IsVisible);
            Assert.Equal(before, HeaderText(window));

            window.Close();
            await Task.CompletedTask;
        });
    }
}
