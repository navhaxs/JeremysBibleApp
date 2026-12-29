using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>
/// A second finger that lands during a pan is ignored by the pan code, so it lifts as a plain tap on a paragraph.
/// The paragraph list used to select that paragraph and scroll it into view, which yanked the text backwards in the
/// middle of a fling (seen in a device trace: a -41 and a -144 dip step 1-3 ms after the ignored finger lifted, with
/// no fling frame writing it). Selection is cleared at once and means nothing here, so it must never move the text.
/// </summary>
public class TapDoesNotScrollTests
{
    [Fact]
    public async Task Selecting_A_Partly_Visible_Paragraph_Does_Not_Move_The_Scroll_Offset()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var main = window.FindByName<MainView>("MainView")!;
            ReaderTestActions.GoTo(window, main, "John", 3);

            var list = main.FindByName<ListBox>("ParagraphList")!;
            var sv = list.Find<ScrollViewer>()!;
            Assert.True(UiTestHelpers.WaitUntil(() => sv.Viewport.Height > 0));

            // A paragraph hanging off the bottom edge: the case where scroll-into-view has something to correct.
            var partlyVisible = ReaderTestActions.Realized(main)
                .Select(x => (x.Item, x.Para, Top: x.Item.TranslatePoint(default, sv)?.Y))
                .Where(x => x.Top is { } t && t > 0 && t < sv.Viewport.Height - 20 &&
                            t + x.Item.Bounds.Height > sv.Viewport.Height + 20)
                .Select(x => x.Para)
                .FirstOrDefault();
            Assert.NotNull(partlyVisible);

            var before = sv.Offset.Y;
            list.SelectedItem = partlyVisible;
            UiTestHelpers.Settle();

            Assert.Equal(before, sv.Offset.Y, precision: 1);
            window.Close();
            await Task.CompletedTask;
        });
    }
}
