using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using MyBibleApp.Helpers;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>
/// Drives real flings through the reading view (launch -> per-frame animation -> scroll offset) and checks how far
/// the content actually moves. The physics itself is covered by FlingPhysicsTests; this proves the view applies it.
/// </summary>
public class FlingScrollTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static ScrollViewer ReaderScroll(MainView main) =>
        main.FindByName<ListBox>("ParagraphList")!.Find<ScrollViewer>()!;

    private static bool IsFlinging(MainView main) =>
        typeof(MainView).GetField("_fling", Private)!.GetValue(main) != null;

    private static void StartFling(MainView main, double velocity) =>
        typeof(MainView).GetMethod("StartFling", Private)!.Invoke(main, [velocity]);

    /// <summary>Steps the headless render clock so animation-frame callbacks run, until the fling ends.</summary>
    private static bool PlayOut(MainView main, int timeoutMs = 10000) =>
        UiTestHelpers.WaitUntil(() =>
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            return !IsFlinging(main);
        }, timeoutMs);

    private static void ScrollTo(MainView main, double y)
    {
        var sv = ReaderScroll(main);
        sv.Offset = new Vector(sv.Offset.X, y);
        UiTestHelpers.Settle();
    }

    [Fact]
    public async Task Fling_Distance_Follows_The_Physics_And_Grows_Faster_Than_Speed()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var main = window.FindByName<MainView>("MainView")!;
            var sv = ReaderScroll(main);

            var travelled = new Dictionary<double, double>();
            foreach (var speed in new[] { 500.0, 1000.0, 2000.0 })
            {
                ScrollTo(main, 0);
                var start = sv.Offset.Y;
                StartFling(main, speed);
                Assert.True(IsFlinging(main), $"a {speed} dip/s release should start a fling");
                Assert.True(PlayOut(main), $"fling at {speed} dip/s never finished");

                travelled[speed] = sv.Offset.Y - start;
                var expected = FlingPhysics.Distance(speed);
                Assert.InRange(travelled[speed], expected * 0.98, expected * 1.02);
            }

            // Faster goes disproportionately further; slower barely coasts.
            Assert.True(travelled[1000] > 2.5 * travelled[500]);
            Assert.True(travelled[2000] > 2.5 * travelled[1000]);
            Assert.True(travelled[500] < 100, "a gentle release should coast only a short way");

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Fling_Upward_Scrolls_Back_By_The_Same_Distance()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var main = window.FindByName<MainView>("MainView")!;
            var sv = ReaderScroll(main);

            ScrollTo(main, 1500);
            var start = sv.Offset.Y;
            StartFling(main, -1000);
            Assert.True(PlayOut(main));

            Assert.InRange(start - sv.Offset.Y, FlingPhysics.Distance(1000) * 0.98, FlingPhysics.Distance(1000) * 1.02);
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Below_Minimum_Release_Does_Not_Fling()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var main = window.FindByName<MainView>("MainView")!;
            StartFling(main, FlingTuning.Default.MinVelocity - 1);
            Assert.False(IsFlinging(main));
            window.Close();
            await Task.CompletedTask;
        });
    }

    // Otherwise the coast keeps adding its own steps on top of the wheel's, and the two fight.
    [Theory]
    [InlineData(200)] // over the text, where the ListBox's scroll viewer takes the wheel
    [InlineData(8)]   // over the left margin, where the view forwards it
    public async Task Turning_The_Mouse_Wheel_Takes_Over_From_A_Fling(double x)
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var main = window.FindByName<MainView>("MainView")!;
            var sv = ReaderScroll(main);

            ScrollTo(main, 1500);
            StartFling(main, 3000);
            // Read when the wheel arrives: the headless input call renders a frame first, which moves the fling.
            var atWheel = double.NaN;
            window.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => atWheel = sv.Offset.Y,
                RoutingStrategies.Tunnel, handledEventsToo: true);

            window.MouseWheel(new Point(x, 400), new Vector(0, 1)); // one notch back up, against the coast
            UiTestHelpers.Settle();

            Assert.False(IsFlinging(main), "the wheel must stop the fling");
            var wheeled = sv.Offset.Y;
            Assert.True(wheeled < atWheel, "the wheel itself should still scroll");

            for (var i = 0; i < 5; i++)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                UiTestHelpers.Settle();
                Thread.Sleep(20);
            }

            Assert.Equal(wheeled, sv.Offset.Y);
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Touching_The_Screen_Stops_A_Fling_Where_It_Is()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var main = window.FindByName<MainView>("MainView")!;
            var sv = ReaderScroll(main);

            ScrollTo(main, 0);
            StartFling(main, 3000);
            // Let it get going, but not finish.
            for (var i = 0; i < 6; i++)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                UiTestHelpers.Settle();
                Thread.Sleep(20);
            }

            Assert.True(IsFlinging(main), "fling should still be running");
            Assert.True(sv.Offset.Y > 0, "fling should have moved the content");

            window.MouseDown(new Point(200, 400), MouseButton.Left);
            UiTestHelpers.Settle();
            Assert.False(IsFlinging(main), "a press must stop the fling");

            var stopped = sv.Offset.Y;
            for (var i = 0; i < 5; i++)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                UiTestHelpers.Settle();
                Thread.Sleep(20);
            }

            Assert.Equal(stopped, sv.Offset.Y);
            window.MouseUp(new Point(200, 400), MouseButton.Left);
            window.Close();
            await Task.CompletedTask;
        });
    }
}
