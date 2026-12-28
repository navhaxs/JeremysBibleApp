using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>Up/Down (and PageUp/PageDown) scroll the scripture without the reader having to be focused first.</summary>
public class KeyScrollTests
{
    private static ScrollViewer Scripture(Window window, string viewName = "MainView")
    {
        var view = window.FindByName<MainView>(viewName)!;
        ScrollViewer? sv = null;
        Assert.True(UiTestHelpers.WaitUntil(() =>
        {
            sv = view.FindByName<ListBox>("ParagraphList")?.Find<ScrollViewer>();
            return sv != null && sv.Extent.Height > sv.Viewport.Height + 500;
        }), $"{viewName} should have more scripture than fits on screen");
        return sv!;
    }

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        UiTestHelpers.Settle();
    }

    /// <summary>Steps the headless render clock until the scripture glides to <paramref name="y"/> and stays there.</summary>
    private static void AssertGlidesTo(ScrollViewer sv, double y)
    {
        Assert.True(UiTestHelpers.WaitUntil(() =>
        {
            Tick();
            return Math.Abs(sv.Offset.Y - y) < 0.5;
        }, 5000), $"never reached {y}, stopped at {sv.Offset.Y}");

        for (var i = 0; i < 10; i++) Tick();
        Assert.Equal(y, sv.Offset.Y, 1.0);
    }

    private static void Tick()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        UiTestHelpers.Settle();
        Thread.Sleep(16);
    }

    [Fact]
    public async Task Arrow_And_Page_Keys_Scroll_Straight_After_Startup()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();
            var sv = Scripture(window);
            var start = sv.Offset.Y;

            // Headless key input pumps a few frames itself, so watch every offset change rather than peeking mid-way.
            var steps = new List<double>();
            sv.PropertyChanged += (_, e) =>
            {
                if (e.Property == ScrollViewer.OffsetProperty) steps.Add(sv.Offset.Y);
            };
            Press(window, PhysicalKey.ArrowDown);
            AssertGlidesTo(sv, start + 50);
            Assert.True(steps.Count >= 3, $"should glide, not jump: {steps.Count} step(s)");
            Assert.Equal(steps.Order(), steps);

            Press(window, PhysicalKey.ArrowUp);
            AssertGlidesTo(sv, start);

            var page = sv.Viewport.Height;
            Press(window, PhysicalKey.PageDown);
            AssertGlidesTo(sv, start + page);

            window.Screenshot("key-scroll");
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Presses_During_A_Glide_Add_Up()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();
            var sv = Scripture(window);
            var start = sv.Offset.Y;

            Press(window, PhysicalKey.ArrowDown);
            Tick();
            Press(window, PhysicalKey.ArrowDown);
            Press(window, PhysicalKey.ArrowDown);
            AssertGlidesTo(sv, start + 150);

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Arrow_Keys_Still_Scroll_After_Clicking_The_Text()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();
            var sv = Scripture(window);
            window.ClickAt(sv.RectIn(window).Center);
            var start = sv.Offset.Y;

            Press(window, PhysicalKey.ArrowDown);
            AssertGlidesTo(sv, start + 50);

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Arrow_Keys_Leave_The_Scripture_Alone_While_A_Menu_Is_Open()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();
            var sv = Scripture(window);
            var start = sv.Offset.Y;

            window.Click(window.FindByName<Button>("AppMenuButton")!);
            Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<StackPanel>("ThemeSwatchPanel") != null));

            Press(window, PhysicalKey.ArrowDown);
            for (var i = 0; i < 10; i++) Tick();
            Assert.Equal(start, sv.Offset.Y, 1.0);

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Arrow_Keys_Scroll_The_Split_Pane_Last_Clicked()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();
            var primary = Scripture(window);
            window.Click(window.FindByName<ToggleButton>("SplitViewToggle")!);
            var secondary = Scripture(window, "SecondaryView");
            primary = Scripture(window);

            window.ClickAt(secondary.RectIn(window).Center);
            var (p, s) = (primary.Offset.Y, secondary.Offset.Y);
            Press(window, PhysicalKey.ArrowDown);
            AssertGlidesTo(secondary, s + 50);
            Assert.Equal(p, primary.Offset.Y, 1.0);

            window.ClickAt(primary.RectIn(window).Center);
            (p, s) = (primary.Offset.Y, secondary.Offset.Y);
            Press(window, PhysicalKey.ArrowDown);
            AssertGlidesTo(primary, p + 50);
            Assert.Equal(s, secondary.Offset.Y, 1.0);

            window.Close();
            await Task.CompletedTask;
        });
    }
}
