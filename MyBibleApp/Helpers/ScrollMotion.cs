using System;

namespace MyBibleApp.Helpers;

/// <summary>A scroll animation driven one frame at a time: a touch <see cref="Fling"/> or a <see cref="KeyGlide"/>.</summary>
public interface IScrollMotion
{
    bool IsFinished { get; }

    /// <summary>Signed velocity right now, DIP/s.</summary>
    double CurrentVelocity { get; }

    /// <summary>Plays <paramref name="dtSeconds"/> more and returns the signed scroll delta (DIP) for that step.</summary>
    double Advance(double dtSeconds);
}

/// <summary>
/// Smooth keyboard scrolling: a critically damped spring pulling towards a target distance. It eases in and out, never
/// passes the target, and further key presses move the target without stopping the motion, so a held key scrolls
/// steadily. Works in distance still to travel rather than absolute offsets, so it survives the reading view shifting
/// its offset when it loads chapters.
/// </summary>
public sealed class KeyGlide : IScrollMotion
{
    /// <summary>Spring rate, 1/s. A single press settles in about 6.6 / this seconds; raise for snappier.</summary>
    public const double Stiffness = 30;

    private const double RestDistance = 0.5;
    private const double RestVelocity = 20;

    private double _remaining;   // signed distance still to travel
    private double _velocity;

    public KeyGlide(double distance) => _remaining = distance;

    public bool IsFinished => _remaining == 0 && _velocity == 0;

    public double CurrentVelocity => _velocity;

    /// <summary>Moves the target by <paramref name="distance"/>, keeping the current velocity.</summary>
    public void Retarget(double distance) => _remaining += distance;

    public double Advance(double dtSeconds)
    {
        if (IsFinished || dtSeconds <= 0) return 0;

        // Exact solution of the spring for this step, so the result does not depend on the frame rate.
        var position = -_remaining;   // relative to the target
        var c = _velocity + Stiffness * position;
        var decay = Math.Exp(-Stiffness * dtSeconds);
        var next = (position + c * dtSeconds) * decay;
        _velocity = (_velocity - Stiffness * c * dtSeconds) * decay;

        if (Math.Abs(next) < RestDistance && Math.Abs(_velocity) < RestVelocity)
        {
            next = 0;
            _velocity = 0;
        }

        _remaining = -next;
        return next - position;
    }
}
