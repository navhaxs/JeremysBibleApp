using System;
using System.Collections.Generic;

namespace MyBibleApp.Helpers;

/// <summary>
/// Estimates a finger's release velocity along one axis from timestamped positions, the way Android's
/// <c>VelocityTracker</c> (LSQ2 strategy) and Flutter's <c>VelocityTracker</c> do: a quadratic least-squares fit
/// over roughly the last 100 ms, evaluated at the newest sample.
///
/// Why not an average or median of per-interval speeds (the previous approach): a flick accelerates right up to
/// the release, so an average over the window reads low, and a median of the last few intervals lags the same
/// way. The fit follows the curve and reports the speed at the moment of release.
///
/// Rules borrowed from Android:
/// - only samples within <see cref="HorizonMs"/> of the newest count;
/// - a gap longer than <see cref="PointerStoppedMs"/> between consecutive samples means the finger stopped, so
///   everything before the gap is ignored;
/// - if the finger was held still for more than <see cref="MaxReleaseGapMs"/> before lifting there is no fling.
///
/// Timestamps should be the OS event times (not the time the handler ran) so that UI-thread jitter cannot skew
/// the result. Positions and timestamps are unit-agnostic; the velocity comes out in position units per second.
/// </summary>
public sealed class TouchVelocityTracker
{
    public const double HorizonMs = 100;
    public const double PointerStoppedMs = 40;
    public const double MaxReleaseGapMs = 100;

    private const int MaxSamples = 32;

    private readonly List<(long T, double Y)> _samples = new(MaxSamples);

    public int Count => _samples.Count;

    public void Reset() => _samples.Clear();

    /// <summary>Adds a sample. Out-of-order samples are ignored; a repeated timestamp replaces the previous position.</summary>
    public void Add(long timeMs, double position)
    {
        if (_samples.Count > 0)
        {
            var last = _samples[^1];
            if (timeMs < last.T) return;
            if (timeMs == last.T)
            {
                _samples[^1] = (timeMs, position);
                return;
            }
        }

        _samples.Add((timeMs, position));
        if (_samples.Count > MaxSamples) _samples.RemoveAt(0);
    }

    /// <summary>
    /// Velocity of the finger (positive = position increasing, i.e. finger moving down the screen) at the moment of
    /// release at <paramref name="releaseTimeMs"/>, or false when there is not enough recent movement to fling.
    /// </summary>
    public bool TryGetVelocity(long releaseTimeMs, out double velocity)
    {
        velocity = 0;
        if (_samples.Count < 2) return false;

        var newest = _samples[^1];
        if (releaseTimeMs - newest.T > MaxReleaseGapMs) return false;

        // Walk back from the newest sample while it is recent and the finger kept moving.
        var first = _samples.Count - 1;
        for (var i = _samples.Count - 2; i >= 0; i--)
        {
            var s = _samples[i];
            if (newest.T - s.T > HorizonMs) break;
            if (_samples[i + 1].T - s.T > PointerStoppedMs) break;
            first = i;
        }

        var n = _samples.Count - first;
        if (n < 2) return false;

        if (n == 2)
        {
            var a = _samples[first];
            var dt = (newest.T - a.T) / 1000.0;
            if (dt <= 0) return false;
            velocity = (newest.Y - a.Y) / dt;
            return true;
        }

        if (!TryFitQuadratic(first, newest.T, out velocity))
        {
            // Degenerate fit: fall back to the endpoints of the usable window.
            var a = _samples[first];
            var dt = (newest.T - a.T) / 1000.0;
            if (dt <= 0) return false;
            velocity = (newest.Y - a.Y) / dt;
        }

        return true;
    }

    /// <summary>
    /// Least-squares fit of y = c0 + c1·s + c2·s² (s = seconds relative to the newest sample, so s ≤ 0) over
    /// samples [first..end); the velocity at the newest sample is the derivative at s = 0, i.e. c1.
    /// </summary>
    private bool TryFitQuadratic(int first, long newestT, out double velocity)
    {
        double s0 = 0, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
        for (var i = first; i < _samples.Count; i++)
        {
            var s = (_samples[i].T - newestT) / 1000.0;
            var y = _samples[i].Y;
            var s_2 = s * s;
            s0 += 1; s1 += s; s2 += s_2; s3 += s_2 * s; s4 += s_2 * s_2;
            t0 += y; t1 += y * s; t2 += y * s_2;
        }

        // Normal equations, solved by Gaussian elimination with partial pivoting.
        var m = new double[3, 4]
        {
            { s0, s1, s2, t0 },
            { s1, s2, s3, t1 },
            { s2, s3, s4, t2 },
        };

        for (var col = 0; col < 3; col++)
        {
            var pivot = col;
            for (var r = col + 1; r < 3; r++)
                if (Math.Abs(m[r, col]) > Math.Abs(m[pivot, col])) pivot = r;
            if (Math.Abs(m[pivot, col]) < 1e-12)
            {
                velocity = 0;
                return false;
            }

            if (pivot != col)
                for (var k = 0; k < 4; k++)
                    (m[col, k], m[pivot, k]) = (m[pivot, k], m[col, k]);

            for (var r = col + 1; r < 3; r++)
            {
                var f = m[r, col] / m[col, col];
                for (var k = col; k < 4; k++) m[r, k] -= f * m[col, k];
            }
        }

        var c2 = m[2, 3] / m[2, 2];
        var c1 = (m[1, 3] - m[1, 2] * c2) / m[1, 1];
        velocity = c1;
        return !double.IsNaN(velocity) && !double.IsInfinity(velocity);
    }
}
