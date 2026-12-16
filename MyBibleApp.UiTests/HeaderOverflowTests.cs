using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>On narrow widths the secondary toolbar actions move into an overflow menu so the title isn't overlapped.</summary>
public class HeaderOverflowTests
{
    private static Rect RectIn(Control control, Window window) =>
        new(control.TranslatePoint(default, window) ?? throw new InvalidOperationException($"{control.Name} not attached"),
            control.Bounds.Size);

    private static void OpenOverflow(Window window) =>
        window.Click(window.FindByName<Button>("OverflowMenuButton")!);

    [Fact]
    public async Task Phone_Header_Moves_Split_And_Reading_Into_Overflow_And_Nothing_Overlaps_The_Title()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            // 360dip: narrower than a real phone (S24 is ~411dip), so a layout that only just fits elsewhere fails here.
            var window = UiTestHelpers.OpenMainWindow(360, 800);

            Assert.True(window.FindByName<Button>("OverflowMenuButton")!.IsEffectivelyVisible, "overflow button should show on a phone");
            Assert.False(window.FindByName<ToggleButton>("SplitViewToggle")!.IsEffectivelyVisible, "split toggle belongs in the overflow");
            Assert.False(window.FindByName<Button>("BibleReadingButton")!.IsEffectivelyVisible, "reading button belongs in the overflow");
            window.Screenshot("header-phone-overflow");

            // The title button must end before the next visible toolbar control starts: no overlap.
            var title = RectIn(window.FindByName<Button>("HeaderLookupButton")!, window);
            foreach (var name in new[] { "AnnotationToggle", "OverflowMenuButton", "JournalsButton" })
            {
                var other = RectIn(window.FindByName<Button>(name) ?? (Control)window.FindByName<ToggleButton>(name)!, window);
                Assert.True(title.Right <= other.Left + 0.5, $"title (right edge {title.Right:F1}) overlaps {name} (left edge {other.Left:F1})");
            }

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Phone_Overflow_Opens_Bible_Reading()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var reading = window.FindByName<BibleReadingView>("BibleReadingView")!;

            OpenOverflow(window);
            Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<Button>("OverflowBibleReadingItem") != null), "overflow menu never opened");
            window.Screenshot("header-phone-overflow-open");
            window.Click(window.FindByName<Button>("OverflowBibleReadingItem")!);

            Assert.True(UiTestHelpers.WaitUntil(() => reading.IsVisible), "My Bible Reading should open from the overflow");
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Phone_Overflow_Toggles_Split_View()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var secondary = window.FindByName<MainView>("SecondaryView")!;
            Assert.False(secondary.IsVisible);

            OpenOverflow(window);
            Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<Button>("OverflowSplitViewItem") != null), "overflow menu never opened");
            Assert.Equal("Split view", window.FindByName<TextBlock>("OverflowSplitViewText")!.Text);
            window.Click(window.FindByName<Button>("OverflowSplitViewItem")!);
            Assert.True(UiTestHelpers.WaitUntil(() => secondary.IsVisible), "split view should open from the overflow");

            // The menu now offers to close it again.
            OpenOverflow(window);
            Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<TextBlock>("OverflowSplitViewText")?.Text == "Close split view"),
                "menu item should read 'Close split view' while split");
            window.Click(window.FindByName<Button>("OverflowSplitViewItem")!);
            Assert.True(UiTestHelpers.WaitUntil(() => !secondary.IsVisible), "split view should close from the overflow");

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Desktop_Header_Keeps_Buttons_And_Hides_Overflow()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(1280, 800);

            Assert.False(window.FindByName<Button>("OverflowMenuButton")!.IsEffectivelyVisible);
            Assert.True(window.FindByName<ToggleButton>("SplitViewToggle")!.IsEffectivelyVisible);
            Assert.True(window.FindByName<Button>("BibleReadingButton")!.IsEffectivelyVisible);
            Assert.Equal(230, window.FindByName<Button>("HeaderLookupButton")!.MinWidth);

            window.Close();
            await Task.CompletedTask;
        });
    }
}
