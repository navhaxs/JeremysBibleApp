using System;

namespace MyBibleApp.Helpers;

/// <summary>Tunable fling constants. All speeds are DIP/s.</summary>
public sealed record FlingTuning
{
    /// <summary>
    /// Higher = stops sooner. 0.015 is Android's <c>ViewConfiguration.getScrollFriction()</c> default; this is the
    /// one knob to turn if flings feel too floaty (try 0.02) or too stiff (try 0.01).
    /// </summary>
    public double Friction { get; init; } = 0.015;

    /// <summary>A release slower than this is a plain drag-and-lift: no coast.</summary>
    public double MinVelocity { get; init; } = 60;

    /// <summary>
    /// Releases faster than this are treated as this fast (Android caps at ~8000 physical px/s, ~3000 DIP/s on a
    /// 2.6x phone). Bounds the longest possible fling.
    /// </summary>
    public double MaxVelocity { get; init; } = 5000;

    public static FlingTuning Default { get; } = new();
}

/// <summary>
/// Fling (momentum scroll) physics ported from Android's <c>OverScroller</c> spline fling, the curve every Android
/// list uses (Flutter's <c>ClampingScrollSimulation</c> and Compose's <c>FlingCalculator</c> are the same maths).
///
/// The point of using it, rather than a fixed per-frame friction: distance grows faster than release speed.
/// With <c>R = ln(0.78)/ln(0.9)</c>, distance ∝ v^(R/(R-1)) ≈ v^1.74 and duration ∝ v^(1/(R-1)) ≈ v^0.74, so a
/// hard flick travels many screens while a gentle one barely coasts. (The old model, speed × 0.88 per frame, made
/// distance exactly linear: v/8.)
///
/// Android drives the position with a 100-entry spline table. This uses a closed-form power curve instead, with the
/// same total distance and duration, and an exponent chosen so the launch velocity is matched exactly:
/// <c>D/T = 0.35·v</c> falls out of the distance and duration formulas, so
/// <c>position(t) = D·(1 − (1 − t/T)^(1/0.35))</c> starts at velocity <c>v</c> and decelerates smoothly to zero.
///
/// Units: DIP and seconds throughout. Android's formula works in physical pixels via the screen's dpi; evaluating
/// it at 160 dpi makes a DIP equal a pixel and gives identical results in DIPs on every density.
/// </summary>
public static class FlingPhysics
{
    // Android's SplineOverScroller constants.
    private const double Inflexion = 0.35;
    private static readonly double DecelerationRate = Math.Log(0.78) / Math.Log(0.9);   // ≈ 2.3582
    private const double GravityEarth = 9.80665;
    private const double InchesPerMeter = 39.37;
    private const double Dpi160 = 160.0;
    private const double PhysicalCoeffScale = 0.84;
    private static readonly double PhysicalCoeff = GravityEarth * InchesPerMeter * Dpi160 * PhysicalCoeffScale;

    /// <summary>Exponent of the position curve: <c>1 / Inflexion</c>.</summary>
    public static double CurveExponent => 1.0 / Inflexion;

    /// <summary>Clamps a launch speed to the tuning's maximum (sign kept).</summary>
    public static double ClampVelocity(double velocity, FlingTuning tuning) =>
        Math.Clamp(velocity, -tuning.MaxVelocity, tuning.MaxVelocity);

    private static double SplineDeceleration(double speed, FlingTuning t) =>
        Math.Log(Inflexion * speed / (t.Friction * PhysicalCoeff));

    /// <summary>Total distance (DIP, always positive) a fling launched at <paramref name="speed"/> DIP/s travels.</summary>
    public static double Distance(double speed, FlingTuning? tuning = null)
    {
        var t = tuning ?? FlingTuning.Default;
        speed = Math.Min(Math.Abs(speed), t.MaxVelocity);
        if (speed <= 0) return 0;
        var decelMinusOne = DecelerationRate - 1.0;
        return t.Friction * PhysicalCoeff * Math.Exp(DecelerationRate / decelMinusOne * SplineDeceleration(speed, t));
    }

    /// <summary>Seconds a fling takes to cover <paramref name="distance"/> DIP: the inverse of <see cref="Distance"/> and <see cref="Duration"/>, with no velocity cap.</summary>
    public static double DurationForDistance(double distance, FlingTuning? tuning = null)
    {
        var t = tuning ?? FlingTuning.Default;
        if (distance <= 0) return 0;
        return Math.Pow(distance / (t.Friction * PhysicalCoeff), 1.0 / DecelerationRate);
    }

    /// <summary>Total duration in seconds of a fling launched at <paramref name="speed"/> DIP/s.</summary>
    public static double Duration(double speed, FlingTuning? tuning = null)
    {
        var t = tuning ?? FlingTuning.Default;
        speed = Math.Min(Math.Abs(speed), t.MaxVelocity);
        if (speed <= 0) return 0;
        return Math.Exp(SplineDeceleration(speed, t) / (DecelerationRate - 1.0));
    }
}

/// <summary>
/// One in-flight fling. Pure and deterministic: feed it elapsed time with <see cref="Advance"/> and apply the
/// returned scroll delta. Position is a function of the animation clock, not of how often it is stepped, so a
/// slow frame cannot lengthen or shorten the coast (the sum of all deltas is always exactly <see cref="TotalDistance"/>).
/// </summary>
public sealed class Fling : IScrollMotion
{
    private readonly double _direction;      // +1 scrolls down (offset increasing), -1 up
    private double _elapsed;
    private double _travelled;               // unsigned distance covered so far

    private Fling(double velocity, double distance, double duration)
    {
        Velocity = velocity;
        _direction = Math.Sign(velocity);
        TotalDistance = distance;
        Duration = duration;
    }

    /// <summary>Signed launch velocity, DIP/s (clamped to the tuning's maximum).</summary>
    public double Velocity { get; }

    /// <summary>Unsigned total distance this fling will cover, DIP.</summary>
    public double TotalDistance { get; }

    /// <summary>Seconds of animation clock the fling lasts.</summary>
    public double Duration { get; }

    public bool IsFinished => _elapsed >= Duration;

    /// <summary>Seconds of animation clock already played.</summary>
    public double Elapsed => _elapsed;

    /// <summary>
    /// Creates a fling for a signed release velocity (positive = scroll down), or null when the release is too slow
    /// to coast (below <see cref="FlingTuning.MinVelocity"/>) or not a number.
    /// </summary>
    public static Fling? Create(double velocity, FlingTuning? tuning = null)
    {
        var t = tuning ?? FlingTuning.Default;
        if (double.IsNaN(velocity) || double.IsInfinity(velocity)) return null;
        if (Math.Abs(velocity) < t.MinVelocity) return null;

        var clamped = FlingPhysics.ClampVelocity(velocity, t);
        var distance = FlingPhysics.Distance(clamped, t);
        var duration = FlingPhysics.Duration(clamped, t);
        if (distance <= 0 || duration <= 0) return null;
        return new Fling(clamped, distance, duration);
    }

    /// <summary>
    /// A fling that comes to rest after exactly <paramref name="signedDistance"/> DIP (sign = direction), for
    /// programmatic scrolls that should feel like the user's flings: it leaves at speed and decelerates along the
    /// same curve. Inverts <see cref="FlingPhysics.Distance"/> (<c>D = K·(0.35·v/K)^(R/(R-1))</c>), which gives the
    /// duration directly as <c>T = (D/K)^(1/R)</c>. Not capped by <see cref="FlingTuning.MaxVelocity"/>: the
    /// distance is what the caller asked for. Null when there is nothing to travel.
    /// </summary>
    public static Fling? ToDistance(double signedDistance, FlingTuning? tuning = null)
    {
        var t = tuning ?? FlingTuning.Default;
        var distance = Math.Abs(signedDistance);
        if (double.IsNaN(distance) || double.IsInfinity(distance) || distance <= 0) return null;

        var duration = FlingPhysics.DurationForDistance(distance, t);
        // Launch speed of the curve: D·exponent/T (see VelocityAt).
        var velocity = Math.Sign(signedDistance) * distance * FlingPhysics.CurveExponent / duration;
        return new Fling(velocity, distance, duration);
    }

    public double CurrentVelocity => VelocityAt(_elapsed);

    /// <summary>Unsigned distance covered after <paramref name="t"/> seconds of animation clock.</summary>
    public double DistanceAt(double t)
    {
        if (t <= 0) return 0;
        if (t >= Duration) return TotalDistance;
        return TotalDistance * (1.0 - Math.Pow(1.0 - t / Duration, FlingPhysics.CurveExponent));
    }

    /// <summary>Signed velocity (DIP/s) after <paramref name="t"/> seconds of animation clock.</summary>
    public double VelocityAt(double t)
    {
        if (t >= Duration) return 0;
        var remaining = 1.0 - Math.Max(0, t) / Duration;
        return _direction * TotalDistance * FlingPhysics.CurveExponent / Duration
               * Math.Pow(remaining, FlingPhysics.CurveExponent - 1.0);
    }

    /// <summary>
    /// Plays <paramref name="dtSeconds"/> more of the animation and returns the signed scroll delta (DIP) to apply
    /// for that step.
    /// </summary>
    public double Advance(double dtSeconds)
    {
        if (IsFinished || dtSeconds <= 0) return 0;
        _elapsed = Math.Min(Duration, _elapsed + dtSeconds);
        var now = DistanceAt(_elapsed);
        var step = now - _travelled;
        _travelled = now;
        return _direction * step;
    }
}
