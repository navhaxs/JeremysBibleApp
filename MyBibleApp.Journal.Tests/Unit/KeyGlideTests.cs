using System;
using System.Collections.Generic;
using MyBibleApp.Helpers;
using Xunit;

namespace MyBibleApp.Journal.Tests.Unit;

public class KeyGlideTests
{
    private const double Frame = 1.0 / 60;

    private static List<double> PlayOut(KeyGlide glide, double dt = Frame)
    {
        var steps = new List<double>();
        while (!glide.IsFinished && steps.Count < 1000)
            steps.Add(glide.Advance(dt));
        Assert.True(glide.IsFinished, "glide never finished");
        return steps;
    }

    private static double Sum(IEnumerable<double> steps)
    {
        double total = 0;
        foreach (var s in steps) total += s;
        return total;
    }

    [Theory]
    [InlineData(50)]
    [InlineData(-50)]
    [InlineData(800)]
    public void Covers_Exactly_The_Distance_Over_Several_Frames(double distance)
    {
        var steps = PlayOut(new KeyGlide(distance));

        Assert.Equal(distance, Sum(steps), 6);
        Assert.InRange(steps.Count, 8, 30);   // a glide, not a jump, and over in under half a second
    }

    [Fact]
    public void Eases_In_And_Out_Without_Overshooting()
    {
        var steps = PlayOut(new KeyGlide(100));

        double travelled = 0, biggest = 0;
        foreach (var step in steps)
        {
            Assert.True(step >= 0, "must never move backwards");
            travelled += step;
            biggest = Math.Max(biggest, step);
            Assert.True(travelled <= 100 + 1e-9, "must never pass the target");
        }
        Assert.True(steps[0] < biggest * 0.6, "should start gently");
        Assert.True(steps[^1] < biggest / 4, "should settle gently");
    }

    [Fact]
    public void Distance_Does_Not_Depend_On_Frame_Rate()
    {
        var fast = new KeyGlide(200);
        var slow = new KeyGlide(200);

        double f = 0, s = 0;
        for (var i = 0; i < 12; i++) f += fast.Advance(1.0 / 120);
        for (var i = 0; i < 3; i++) s += slow.Advance(1.0 / 30);

        Assert.Equal(f, s, 6);
    }

    [Fact]
    public void Retarget_Adds_Distance_And_Keeps_Moving()
    {
        var glide = new KeyGlide(50);
        double travelled = 0;
        for (var i = 0; i < 4; i++) travelled += glide.Advance(Frame);
        var speed = glide.CurrentVelocity;

        glide.Retarget(50);
        Assert.Equal(speed, glide.CurrentVelocity);   // no stutter at the moment of the next key press

        travelled += Sum(PlayOut(glide));
        Assert.Equal(100, travelled, 6);
    }

    [Fact]
    public void Opposite_Key_Turns_Back()
    {
        var glide = new KeyGlide(50);
        double travelled = 0;
        for (var i = 0; i < 4; i++) travelled += glide.Advance(Frame);

        glide.Retarget(-50);
        travelled += Sum(PlayOut(glide));

        Assert.Equal(0, travelled, 6);
    }
}
