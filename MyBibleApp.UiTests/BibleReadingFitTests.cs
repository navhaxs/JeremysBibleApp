using Avalonia.Controls;
using MyBibleApp.PanZoom;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>
/// "My Bible Reading" should open fitted to the screen's width. The vertical scrollbar takes width from the
/// viewport, so a book grid sized to the whole pane overflows sideways by exactly that much.
/// </summary>
public class BibleReadingFitTests
{
    // 800 is a portrait tablet; at 851 the tab strip leaves the pane itself about 800 wide.
    [Theory]
    [InlineData(800)]
    [InlineData(851)]
    public async Task Opens_Without_Horizontal_Scrolling_On_A_Tablet(int width)
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(width, 1265);
            var reading = window.FindByName<BibleReadingView>("BibleReadingView")!;
            window.Click(window.FindByName<Button>("BibleReadingButton") is { IsEffectivelyVisible: true } direct
                ? direct
                : OpenOverflowItem(window));
            Assert.True(UiTestHelpers.WaitUntil(() => reading.IsVisible));

            var pan = reading.Find<PanZoomView>()!;
            Assert.True(UiTestHelpers.WaitUntil(() => pan.InnerScrollViewer is { } s && s.Extent.Height > s.Viewport.Height),
                "the reading grid should be taller than the screen");
            UiTestHelpers.Settle();
            window.Screenshot($"bible-reading-tablet-{width}");

            var sv = pan.InnerScrollViewer!;
            Assert.True(sv.Extent.Width <= sv.Viewport.Width + 0.5,
                $"content is {sv.Extent.Width} wide but the viewport only {sv.Viewport.Width}");
        });
    }

    private static Button OpenOverflowItem(Window window)
    {
        window.Click(window.FindByName<Button>("OverflowMenuButton")!);
        Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<Button>("OverflowBibleReadingItem") != null));
        return window.FindByName<Button>("OverflowBibleReadingItem")!;
    }
}
