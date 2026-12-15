using Avalonia.Controls;
using MyBibleApp.Models;
using MyBibleApp.Services.Sync;
using MyBibleApp.UiTests.Support;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>Each test must start from a fresh app: persisted tab state from an earlier test must not leak in.</summary>
public class StateIsolationTests
{
    private static string? HeaderText(Window window) =>
        (window.FindByName<Button>("HeaderLookupButton")?.Content as TextBlock)?.Text;

    private static IEnumerable<string> PersistedFiles() =>
        Directory.GetFiles(AppPaths.Root, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(AppPaths.UsxCacheDirectory, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task New_Window_Starts_Fresh_After_Previous_Window_Persisted_Tab_State()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            // First window: navigate to John 3:16 and wait until the app has really persisted state under DataDir.
            var first = UiTestHelpers.OpenMainWindow();
            first.Click(first.FindByName<Button>("HeaderLookupButton")!);
            Assert.True(UiTestHelpers.WaitUntil(() => first.FindByName<ListBox>("LookupBooksList") != null));
            first.FindByName<ListBox>("LookupBooksList")!.SelectedItem =
                first.FindByName<ListBox>("LookupBooksList")!.Items.OfType<ScriptureLookupBook>().Single(b => b.Name == "John");
            UiTestHelpers.Settle();
            first.FindByName<ListBox>("LookupChaptersList")!.SelectedItem = 3;
            UiTestHelpers.Settle();
            first.FindByName<ListBox>("LookupVersesList")!.SelectedItem = 16;
            UiTestHelpers.Settle();
            first.Click(first.Find<Button>(b => b.IsEffectivelyVisible && b.Content as string == "Go")!);
            Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(first) == "John 3:16"));
            Assert.True(UiTestHelpers.WaitUntil(() => PersistedFiles().Any()),
                "app never wrote any state under the test DataDir (isolation or persistence broken)");
            first.Close();

            // Second window must not inherit John 3:16.
            var second = UiTestHelpers.OpenMainWindow();
            Assert.Equal("Genesis 1:1", HeaderText(second));
            Assert.Equal(1, second.FindByName<StackPanel>("TabButtonsHost")!.Children.Count);
            second.Close();
            await Task.CompletedTask;
        });
    }
}
