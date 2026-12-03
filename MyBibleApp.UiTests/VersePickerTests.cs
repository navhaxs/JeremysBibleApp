using Avalonia.Controls;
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
            "lookup flyout content never appeared in the visual tree");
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

            var go = window.Find<Button>(b => b.Content as string == "Go");
            Assert.NotNull(go);
            window.Click(go!);

            Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) == "John 3:16"),
                $"header stayed '{HeaderText(window)}' after Go");
            window.Screenshot("versepicker-john-3-16");
            window.Close();
            await Task.CompletedTask;
        });
    }
}
