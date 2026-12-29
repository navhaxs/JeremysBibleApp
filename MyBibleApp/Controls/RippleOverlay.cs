using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MyBibleApp.Controls;

/// <summary>
/// Draws expanding, fading concentric rings around a point, like the Windows "Find my mouse pointer"
/// effect. Sits above content, never takes input. Call <see cref="Start"/> to play once.
/// </summary>
public sealed class RippleOverlay : Control
{
    private const int RingCount = 3;
    private const double DurationMs = 1400;
    private const double RingStaggerMs = 180;

    private Point _center;
    private double _startRadius;
    private double _endRadius;
    private IBrush _brush = Brushes.Gray;
    private TimeSpan? _t0;
    private double _elapsedMs;
    private bool _running;

    public RippleOverlay()
    {
        IsHitTestVisible = false;
    }

    private Func<(Point Center, double Size)?>? _locate;

    /// <summary>
    /// Plays the ripple. <paramref name="locate"/> is asked for the target's centre (in this control's
    /// coordinates) and size on every frame, so the rings stay pinned to the target if it moves (the user
    /// scrolling or zooming mid-ripple). Returning null ends the ripple.
    /// </summary>
    public void Start(Func<(Point Center, double Size)?> locate, IBrush brush)
    {
        _locate = locate;
        if (!Apply()) return;
        _brush = brush;
        _t0 = null; // restart the clock on the next frame
        _elapsedMs = 0;

        if (_running) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _running = true;
        top.RequestAnimationFrame(OnFrame);
    }

    // Refreshes centre and radii from the target's current position.
    private bool Apply()
    {
        if (_locate?.Invoke() is not { } target) return false;
        _center = target.Center;
        _startRadius = target.Size * 0.5;
        _endRadius = Math.Max(target.Size * 4, 90);
        return true;
    }

    private void OnFrame(TimeSpan now)
    {
        if (!Apply())
        {
            _running = false;
            InvalidateVisual();
            return;
        }

        _t0 ??= now;
        _elapsedMs = (now - _t0.Value).TotalMilliseconds;
        InvalidateVisual();

        if (_elapsedMs >= DurationMs + RingStaggerMs * (RingCount - 1) ||
            TopLevel.GetTopLevel(this) is not { } top)
        {
            _running = false;
            return;
        }

        top.RequestAnimationFrame(OnFrame);
    }

    public override void Render(DrawingContext context)
    {
        if (!_running) return;
        for (var i = 0; i < RingCount; i++)
        {
            var t = (_elapsedMs - i * RingStaggerMs) / DurationMs;
            if (t <= 0 || t >= 1) continue;
            var eased = 1 - Math.Pow(1 - t, 3); // ease-out cubic
            // Inward: rings start wide, converge on the target, fade in then out.
            var radius = _endRadius + (_startRadius - _endRadius) * eased;
            var alpha = Math.Sin(Math.PI * t);
            var thickness = 1 + 3 * t;
            using (context.PushOpacity(alpha))
                context.DrawEllipse(null, new Pen(_brush, thickness), _center, radius, radius);
        }
    }
}
