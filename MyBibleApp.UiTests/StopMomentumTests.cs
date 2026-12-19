using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using MyBibleApp.PanZoom;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>
/// "My Bible Reading" pans with Avalonia's built-in scroll gesture, whose finger-lift coast keeps running until a
/// new touch lands on the scrolling surface. These tests drive the real scroll presenter with the same gesture
/// events the recogniser raises, to prove <c>PanZoomView.StopMomentum</c> ends a coast that is already running.
/// </summary>
public class StopMomentumTests
{
    private const int GestureId = 4242;

    private static (BibleReadingView Reading, PanZoomView Pan, ScrollViewer Sv, ScrollContentPresenter Presenter) OpenReading(Window window)
    {
        var reading = window.FindByName<BibleReadingView>("BibleReadingView")!;
        window.Click(window.FindByName<Button>("OverflowMenuButton")!);
        Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<Button>("OverflowBibleReadingItem") != null));
        window.Click(window.FindByName<Button>("OverflowBibleReadingItem")!);
        Assert.True(UiTestHelpers.WaitUntil(() => reading.IsVisible));

        var pan = reading.Find<PanZoomView>()!;
        Assert.True(UiTestHelpers.WaitUntil(() => pan.InnerScrollViewer is { } s && s.Extent.Height > s.Viewport.Height + 500),
            "the reading grid should be taller than the screen");
        var sv = pan.InnerScrollViewer!;
        return (reading, pan, sv, sv.Find<ScrollContentPresenter>()!);
    }

    private static ScrollGestureEventArgs Tick(ScrollContentPresenter presenter, double dy)
    {
        var args = new ScrollGestureEventArgs(GestureId, new Vector(0, dy));
        presenter.RaiseEvent(args);
        return args;
    }

    // The recogniser raises this from inside Avalonia; its constructor is internal, so build it reflectively.
    private static void StartCoast(ScrollContentPresenter presenter)
    {
        var args = (RoutedEventArgs)Activator.CreateInstance(
            typeof(ScrollGestureInertiaStartingEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [GestureId, new Vector(0, -1500)],
            culture: null)!;
        presenter.RaiseEvent(args);
    }

    [Fact]
    public async Task StopMomentum_Ends_A_Running_Coast_And_Holds_The_Offset()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var (_, pan, sv, presenter) = OpenReading(window);

            sv.Offset = new Vector(sv.Offset.X, 600);
            UiTestHelpers.Settle();
            StartCoast(presenter);

            // Control: an ordinary coast frame scrolls and lets the gesture carry on.
            var before = sv.Offset.Y;
            var normal = Tick(presenter, -40);
            Assert.NotEqual(before, sv.Offset.Y);
            Assert.False(normal.ShouldEndScrollGesture, "a coast frame must not end the coast by itself");

            // The "scroll to current" button scrolls somewhere, then stops the momentum.
            sv.Offset = new Vector(sv.Offset.X, 1500);
            UiTestHelpers.Settle();
            var held = sv.Offset;
            pan.StopMomentum(held);

            var stopping = Tick(presenter, -40);
            Assert.True(stopping.ShouldEndScrollGesture, "the next coast frame must end the gesture");
            Assert.Equal(held, sv.Offset);   // the frame's own nudge is undone

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task StopMomentum_With_No_Coast_Running_Does_Not_Affect_The_Next_Drag()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var (_, pan, sv, presenter) = OpenReading(window);

            sv.Offset = new Vector(sv.Offset.X, 600);
            UiTestHelpers.Settle();
            pan.StopMomentum(sv.Offset);   // nothing is coasting: must be a no-op

            // A genuine drag frame afterwards must scroll normally and not be cut short.
            var before = sv.Offset.Y;
            var drag = Tick(presenter, -40);
            Assert.NotEqual(before, sv.Offset.Y);
            Assert.False(drag.ShouldEndScrollGesture);

            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task A_Stop_Request_Does_Not_Outlive_The_Coast()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow(390, 844);
            var (_, pan, sv, presenter) = OpenReading(window);

            sv.Offset = new Vector(sv.Offset.X, 600);
            UiTestHelpers.Settle();
            StartCoast(presenter);
            pan.StopMomentum(sv.Offset);
            presenter.RaiseEvent(new ScrollGestureEndedEventArgs(GestureId));   // the coast ended on its own first

            // The next, unrelated gesture must not inherit the stale stop request.
            StartCoast(presenter);
            var tick = Tick(presenter, -40);
            Assert.False(tick.ShouldEndScrollGesture);

            window.Close();
            await Task.CompletedTask;
        });
    }
}
