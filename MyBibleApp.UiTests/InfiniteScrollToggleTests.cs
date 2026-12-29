using Avalonia.Controls;
using Avalonia.Headless;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>Turning infinite scroll back on must not move the reader somewhere else in the book.</summary>
public class InfiniteScrollToggleTests
{
    [Fact]
    public async Task Turning_It_On_Late_In_A_Book_Stays_Near_The_Current_Chapter()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var main = window.FindByName<MainView>("MainView")!;
            var vm = (ScriptureViewModel)main.DataContext!;
            vm.AppVM.IsInfiniteScrollEnabled = false;
            Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupBooks.Any(b => b.Name == "Psalms")), "book list never loaded");
            Assert.True((await vm.TryLoadBookFromApiAsync("PSA", 119, 1)).Success);
            await main.NavigateToVerseAsync(119, 1);

            var header = window.FindByName<Button>("HeaderLookupButton")!;
            string HeaderText() => (header.Content as TextBlock)?.Text ?? "";
            Assert.True(UiTestHelpers.WaitUntil(() => HeaderText() == "Psalms 119:1"), $"never arrived: {HeaderText()}");

            vm.AppVM.IsInfiniteScrollEnabled = true;

            // Long enough for window loading and trimming to react to the new scroll position.
            var deadline = DateTime.UtcNow.AddSeconds(1);
            UiTestHelpers.WaitUntil(() =>
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                return DateTime.UtcNow >= deadline;
            });
            window.Screenshot("infinite-scroll-turned-on");

            var chapter = int.Parse(HeaderText().Split(' ', ':')[1]);
            Assert.InRange(chapter, 116, 119);
        });
    }
}
