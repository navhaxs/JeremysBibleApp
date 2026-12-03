using Avalonia.Controls;
using MyBibleApp.UiTests.Support;
using Xunit;

namespace MyBibleApp.UiTests;

public class TabBarTests
{
    [Fact]
    public async Task AddTab_Increases_Tab_Count()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();
            var tabs = window.FindByName<StackPanel>("TabButtonsHost")!;
            Assert.True(UiTestHelpers.WaitUntil(() => tabs.Children.Count == 1), "startup should leave exactly one tab");

            window.Click(window.FindByName<Button>("AddTabButton")!);

            Assert.True(UiTestHelpers.WaitUntil(() => tabs.Children.Count == 2),
                $"expected 2 tabs after clicking +, found {tabs.Children.Count}");
            window.Screenshot("after-add-tab");
            window.Close();
            await Task.CompletedTask;
        });
    }
}
