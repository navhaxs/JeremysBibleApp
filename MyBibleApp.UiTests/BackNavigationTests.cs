using Avalonia.Controls;
using Avalonia.Interactivity;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>
/// Android's back button reaches the app as <see cref="TopLevel.BackRequested"/>. Back must close the top-most
/// transient layer and consume the press; with nothing open it must stay unhandled so the app can exit as usual.
/// </summary>
public class BackNavigationTests
{
    /// <summary>Raises the same event the Android backend raises; returns whether the app handled it.</summary>
    private static bool PressBack(Window window)
    {
        var args = new RoutedEventArgs(TopLevel.BackRequestedEvent);
        window.RaiseEvent(args);
        UiTestHelpers.Settle();
        return args.Handled;
    }

    [Fact]
    public async Task Back_With_Nothing_Open_Is_Not_Handled()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            Assert.False(PressBack(window), "back with nothing open must fall through so the app can exit");
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Back_Closes_Phone_Verse_Picker_Then_Falls_Through()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);

            // Left part of the header button: at phone width its centre runs under the neighbouring toolbar icons.
            var header = window.FindByName<Button>("HeaderLookupButton")!;
            var c = header.CentreIn(window);
            window.ClickAt(new Avalonia.Point(c.X - header.Bounds.Width / 2 + 40, c.Y));
            var overlay = window.FindByName<Grid>("CompactLookupOverlay")!;
            Assert.True(overlay.IsVisible, "picker should be open");

            Assert.True(PressBack(window), "back should be consumed while the picker is open");
            Assert.False(overlay.IsVisible, "back should close the picker");

            Assert.False(PressBack(window), "a second back, with nothing open, must not be consumed");
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Back_Closes_Bible_Reading_Screen()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);

            var reading = window.FindByName<BibleReadingView>("BibleReadingView")!;
            // On a phone the Bible Reading action lives in the header's overflow menu.
            window.Click(window.FindByName<Button>("OverflowMenuButton")!);
            Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<Button>("OverflowBibleReadingItem") != null), "overflow menu never opened");
            window.Click(window.FindByName<Button>("OverflowBibleReadingItem")!);
            Assert.True(UiTestHelpers.WaitUntil(() => reading.IsVisible), "reading screen should open");

            Assert.True(PressBack(window), "back should be consumed while the reading screen is open");
            Assert.False(reading.IsVisible, "back should close the reading screen");
            Assert.False(PressBack(window));
            window.Close();
            await Task.CompletedTask;
        });
    }
}
