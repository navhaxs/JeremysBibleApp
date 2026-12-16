using MyBibleApp.Helpers;
using Xunit;

namespace MyBibleApp.Journal.Tests.Unit;

public class TouchVelocityTrackerTests
{
    private static TouchVelocityTracker Track(int count, int stepMs, System.Func<double, double> y, long startMs = 1000)
    {
        var tracker = new TouchVelocityTracker();
        for (var i = 0; i < count; i++)
        {
            var t = i * stepMs;                       // ms since first sample
            tracker.Add(startMs + t, y(t / 1000.0));  // y as a function of seconds
        }

        return tracker;
    }

    [Fact]
    public void NotEnoughSamples_NoVelocity()
    {
        var tracker = new TouchVelocityTracker();
        Assert.False(tracker.TryGetVelocity(1000, out _));
        tracker.Add(1000, 0);
        Assert.False(tracker.TryGetVelocity(1000, out _));
    }

    [Theory]
    [InlineData(8)]     // 120 Hz touch
    [InlineData(16)]    // 60 Hz touch
    public void ConstantSpeed_IsReadBack(int stepMs)
    {
        var tracker = Track(10, stepMs, s => 100 + 1500 * s);
        var newest = 1000 + 9 * stepMs;
        Assert.True(tracker.TryGetVelocity(newest, out var v));
        Assert.Equal(1500, v, 1);
    }

    [Fact]
    public void Direction_IsPreserved()
    {
        var tracker = Track(10, 10, s => 500 - 900 * s);
        Assert.True(tracker.TryGetVelocity(1000 + 90, out var v));
        Assert.Equal(-900, v, 1);
    }

    [Fact]
    public void AcceleratingFlick_ReportsSpeedAtRelease_NotWindowAverage()
    {
        // y = 1000 s² -> speed at time s is 2000 s. Over the last 80 ms the finger speeds up to 160 px/s
        // from 0 (average 80); the fit must report the final 160, the average would read half of it.
        var tracker = Track(9, 10, s => 1000 * s * s);
        Assert.True(tracker.TryGetVelocity(1000 + 80, out var v));
        Assert.Equal(160, v, 1);

        // For contrast, what the old endpoint average would have said.
        var average = (1000 * 0.08 * 0.08 - 0) / 0.08;
        Assert.True(v > average * 1.9);
    }

    [Fact]
    public void FingerHeldStillBeforeLifting_NoFling()
    {
        var tracker = Track(10, 10, s => 2000 * s);
        // Newest sample at +90 ms; the finger then rests for 150 ms before the release event.
        Assert.False(tracker.TryGetVelocity(1000 + 90 + 150, out _));
        Assert.True(tracker.TryGetVelocity(1000 + 90 + 20, out _));
    }

    [Fact]
    public void PauseMidGesture_IgnoresMovementBeforeThePause()
    {
        var tracker = new TouchVelocityTracker();
        // A fast swipe, then the finger stops for 60 ms (> pointer-stopped gap), then barely drifts.
        for (var i = 0; i < 5; i++) tracker.Add(1000 + i * 10, i * 30.0);   // 3000 px/s
        tracker.Add(1100, 120.0);
        tracker.Add(1108, 120.1);
        tracker.Add(1116, 120.2);

        Assert.True(tracker.TryGetVelocity(1120, out var v));
        Assert.InRange(System.Math.Abs(v), 0, 50);   // reads the rest, not the earlier swipe
    }

    [Fact]
    public void OnlyTheLastHundredMilliseconds_Count()
    {
        // 200 ms crawling at 100 px/s, then 100 ms flicking at 2000 px/s.
        var tracker = new TouchVelocityTracker();
        long t = 1000;
        double y = 0;
        for (var i = 0; i < 20; i++) { tracker.Add(t, y); t += 10; y += 1; }
        for (var i = 0; i < 11; i++) { tracker.Add(t, y); t += 10; y += 20; }

        Assert.True(tracker.TryGetVelocity(t - 10, out var v));
        Assert.Equal(2000, v, 0);
    }

    [Fact]
    public void RepeatedTimestamp_ReplacesPosition_OutOfOrderIsIgnored()
    {
        var tracker = new TouchVelocityTracker();
        tracker.Add(1000, 0);
        tracker.Add(1010, 10);
        tracker.Add(1010, 20);   // same ms: replaces
        tracker.Add(1005, 999);  // older than newest: ignored
        tracker.Add(1020, 40);
        Assert.Equal(3, tracker.Count);
        Assert.True(tracker.TryGetVelocity(1020, out var v));
        Assert.Equal(2000, v, 0);
    }

    [Fact]
    public void Reset_ForgetsEverything()
    {
        var tracker = Track(10, 10, s => 1000 * s);
        tracker.Reset();
        Assert.Equal(0, tracker.Count);
        Assert.False(tracker.TryGetVelocity(1090, out _));
    }

    [Fact]
    public void TwoSamples_UseTheirSlope()
    {
        var tracker = new TouchVelocityTracker();
        tracker.Add(1000, 0);
        tracker.Add(1020, 30);
        Assert.True(tracker.TryGetVelocity(1020, out var v));
        Assert.Equal(1500, v, 6);
    }
}
