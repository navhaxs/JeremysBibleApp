using System;
using MyBibleApp.Helpers;
using Xunit;

namespace MyBibleApp.Journal.Tests.Unit;

public class FlingPhysicsTests
{
    [Fact]
    public void Distance_GrowsFasterThanReleaseSpeed()
    {
        // The whole point of the port: doubling the speed more than doubles the distance.
        Assert.True(FlingPhysics.Distance(1000) > 2.5 * FlingPhysics.Distance(500));
        Assert.True(FlingPhysics.Distance(2000) > 2.5 * FlingPhysics.Distance(1000));
        Assert.True(FlingPhysics.Distance(4000) > 2.5 * FlingPhysics.Distance(2000));
    }

    [Theory]
    // Android's spline fling distance (OverScroller), evaluated in DIP. A drift here means the port changed feel.
    [InlineData(500, 58)]
    [InlineData(1000, 194)]
    [InlineData(2000, 647)]
    public void Distance_MatchesAndroidSplineFling(double speed, double expectedDip) =>
        Assert.InRange(FlingPhysics.Distance(speed), expectedDip * 0.95, expectedDip * 1.05);

    [Fact]
    public void Duration_GrowsSlowerThanDistance()
    {
        // A harder flick coasts longer, but not proportionally: ~v^0.74.
        var ratio = FlingPhysics.Duration(2000) / FlingPhysics.Duration(1000);
        Assert.InRange(ratio, 1.5, 1.8);
    }

    [Fact]
    public void Distance_IsCappedAtMaxVelocity()
    {
        var tuning = FlingTuning.Default;
        Assert.Equal(FlingPhysics.Distance(tuning.MaxVelocity), FlingPhysics.Distance(tuning.MaxVelocity * 10), 6);
        Assert.Equal(FlingPhysics.Distance(1000), FlingPhysics.Distance(-1000), 9);
    }

    [Fact]
    public void HigherFriction_StopsSooner()
    {
        var stiff = new FlingTuning { Friction = 0.025 };
        Assert.True(FlingPhysics.Distance(2000, stiff) < FlingPhysics.Distance(2000));
        Assert.True(FlingPhysics.Duration(2000, stiff) < FlingPhysics.Duration(2000));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(-59)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Create_TooSlowOrInvalid_ReturnsNull(double velocity) =>
        Assert.Null(Fling.Create(velocity));

    [Fact]
    public void Create_ClampsLaunchVelocityAndKeepsSign()
    {
        var up = Fling.Create(-99999)!;
        Assert.Equal(-FlingTuning.Default.MaxVelocity, up.Velocity);
        Assert.Equal(FlingPhysics.Distance(FlingTuning.Default.MaxVelocity), up.TotalDistance, 9);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(1500)]
    [InlineData(4000)]
    public void Position_StartsAtLaunchVelocity(double velocity)
    {
        var fling = Fling.Create(velocity)!;
        const double dt = 1e-5;
        var measured = fling.DistanceAt(dt) / dt;
        Assert.Equal(velocity, measured, velocity * 0.01);          // within 1%
        Assert.Equal(velocity, fling.VelocityAt(0), velocity * 0.001);
    }

    [Fact]
    public void Velocity_DecreasesMonotonicallyToZero()
    {
        var fling = Fling.Create(2500)!;
        var previous = double.MaxValue;
        for (var i = 0; i <= 100; i++)
        {
            var v = fling.VelocityAt(fling.Duration * i / 100.0);
            Assert.True(v <= previous + 1e-9);
            previous = v;
        }

        Assert.Equal(0, fling.VelocityAt(fling.Duration), 9);
    }

    [Theory]
    [InlineData(1.0 / 60)]
    [InlineData(1.0 / 120)]
    [InlineData(0.05)]
    [InlineData(0.7)]   // a stall: one giant step must not change where the fling ends up
    public void Advance_AlwaysSumsToTotalDistance(double step)
    {
        var fling = Fling.Create(3000)!;
        double sum = 0;
        var guard = 0;
        while (!fling.IsFinished && guard++ < 100000)
            sum += fling.Advance(step);

        Assert.True(fling.IsFinished);
        Assert.Equal(fling.TotalDistance, sum, 6);
    }

    [Fact]
    public void Advance_IrregularFrames_SameTotalAsSteadyFrames()
    {
        var steady = Fling.Create(2200)!;
        var jittery = Fling.Create(2200)!;
        double a = 0, b = 0;
        while (!steady.IsFinished) a += steady.Advance(1.0 / 60);
        var rng = new Random(7);
        while (!jittery.IsFinished) b += jittery.Advance(0.004 + rng.NextDouble() * 0.04);
        Assert.Equal(a, b, 6);
    }

    [Fact]
    public void Advance_NegativeVelocity_ScrollsUp()
    {
        var fling = Fling.Create(-1800)!;
        double sum = 0;
        while (!fling.IsFinished)
        {
            var delta = fling.Advance(1.0 / 60);
            Assert.True(delta <= 0);
            sum += delta;
        }

        Assert.Equal(-fling.TotalDistance, sum, 6);
    }

    [Fact]
    public void Advance_AfterFinished_DoesNothing()
    {
        var fling = Fling.Create(1000)!;
        fling.Advance(fling.Duration + 1);
        Assert.True(fling.IsFinished);
        Assert.Equal(0, fling.Advance(0.1));
    }

    [Fact]
    public void Advance_NonPositiveStep_DoesNothing()
    {
        var fling = Fling.Create(1000)!;
        Assert.Equal(0, fling.Advance(0));
        Assert.Equal(0, fling.Advance(-0.5));
        Assert.Equal(0, fling.Elapsed);
    }
}
