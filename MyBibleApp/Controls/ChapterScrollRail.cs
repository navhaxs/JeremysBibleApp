using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering;
using MyBibleApp.Helpers;

namespace MyBibleApp.Controls;

/// <summary>
/// The reader's scrollbar, floating over the text: a thumb that shows the current chapter number and, while the user
/// is dragging or panning fast, a line per chapter with as many numbers as fit, on a curtain that fades out towards
/// the text. All of it fades in and out as one (<see cref="IsRevealed"/>).
/// With one chapter loaded at a time there are no chapters to move between, so it is a plain scrollbar instead
/// (<see cref="IsPlain"/>).
/// The control is much wider than what takes input: only the thumb and, with <see cref="TrackTakesInput"/>, the track
/// (an unpainted strip at the right edge) are hit-testable, so text and footnote chips under the rest stay tappable.
/// </summary>
public sealed class ChapterScrollRail : Control, ICustomHitTest
{
    public const double TrackWidth = 12;
    private const double ThumbHeight = 28;
    private const double ThumbMinWidth = 40;
    private const double ThumbTip = 11;
    private const double ThumbRightGap = 3;
    private const double ThumbRadius = 8;
    private const double ThumbTextSize = 14;
    // Under a finger the thumb grows leftwards, past the control's own width, and its number moves to the far end,
    // where the finger (resting by the screen edge) does not cover it.
    private const double HeldThumbWidth = 100;
    private const double HeldThumbHeight = 56;
    private const double HeldThumbTip = 18;
    private const double HeldThumbRadius = 14;
    private const double HeldThumbTextSize = 26;
    private const double HeldNumberSlot = 50;
    // Positions run between these insets so the thumb is fully visible at both ends.
    private const double EndInset = ThumbHeight / 2;
    private const double PlainThumbWidth = 6;
    private const double PlainThumbMinHeight = 40;
    // The plain thumb is too thin to grab with a finger, so it takes input over this much of the edge.
    private const double PlainThumbHitWidth = 24;

    // Hit area beyond the painted thumb (48dip is the usual minimum touch target).
    public const double TouchTargetSize = 48;
    private const double ThumbHitSlopX = 12;

    public static readonly StyledProperty<double> ThumbFractionProperty =
        AvaloniaProperty.Register<ChapterScrollRail, double>(nameof(ThumbFraction));

    public static readonly StyledProperty<bool> ShowMarksProperty =
        AvaloniaProperty.Register<ChapterScrollRail, bool>(nameof(ShowMarks));

    public static readonly StyledProperty<IBrush?> ThumbBrushProperty =
        AvaloniaProperty.Register<ChapterScrollRail, IBrush?>(nameof(ThumbBrush));

    public static readonly StyledProperty<IBrush?> ThumbTextBrushProperty =
        AvaloniaProperty.Register<ChapterScrollRail, IBrush?>(nameof(ThumbTextBrush));

    public static readonly StyledProperty<IBrush?> MarkBrushProperty =
        AvaloniaProperty.Register<ChapterScrollRail, IBrush?>(nameof(MarkBrush));

    public static readonly StyledProperty<IBrush?> CurtainBrushProperty =
        AvaloniaProperty.Register<ChapterScrollRail, IBrush?>(nameof(CurtainBrush));

    public static readonly StyledProperty<double> HeldProgressProperty =
        AvaloniaProperty.Register<ChapterScrollRail, double>(nameof(HeldProgress));

    private IReadOnlyList<ChapterRailLayout.Chapter> _chapters = [];
    private IReadOnlyList<ChapterRailLayout.Mark>? _marks;

    private bool _isRevealed;
    private bool _isPlain;
    private double _viewportShare = 1;

    public ChapterScrollRail() => Opacity = 0;

    static ChapterScrollRail()
    {
        AffectsRender<ChapterScrollRail>(ThumbFractionProperty, ShowMarksProperty, ThumbBrushProperty,
            ThumbTextBrushProperty, MarkBrushProperty, CurtainBrushProperty, HeldProgressProperty);
    }

    /// <summary>Set while a finger is on the thumb, which grows so the chapter number shows past it.</summary>
    public bool IsHeld
    {
        set => SetValue(HeldProgressProperty, value ? 1 : 0);
    }

    /// <summary>How far the thumb has grown, 0..1. Animated by a transition on the control.</summary>
    public double HeldProgress => GetValue(HeldProgressProperty);

    /// <summary>Position through the book, 0..1.</summary>
    public double ThumbFraction
    {
        get => GetValue(ThumbFractionProperty);
        set => SetValue(ThumbFractionProperty, value);
    }

    /// <summary>
    /// Whether the rail is showing. While faded out only the track takes input, so an invisible thumb never
    /// blocks the text under it.
    /// </summary>
    public bool IsRevealed
    {
        get => _isRevealed;
        set
        {
            _isRevealed = value;
            Opacity = value ? 1 : 0;
        }
    }

    public bool ShowMarks
    {
        get => GetValue(ShowMarksProperty);
        set => SetValue(ShowMarksProperty, value);
    }

    public IBrush? ThumbBrush
    {
        get => GetValue(ThumbBrushProperty);
        set => SetValue(ThumbBrushProperty, value);
    }

    public IBrush? ThumbTextBrush
    {
        get => GetValue(ThumbTextBrushProperty);
        set => SetValue(ThumbTextBrushProperty, value);
    }

    public IBrush? MarkBrush
    {
        get => GetValue(MarkBrushProperty);
        set => SetValue(MarkBrushProperty, value);
    }

    /// <summary>The page colour, for the curtain that keeps lines and numbers readable over text.</summary>
    public IBrush? CurtainBrush
    {
        get => GetValue(CurtainBrushProperty);
        set => SetValue(CurtainBrushProperty, value);
    }

    /// <summary>
    /// False where fingers are the pointer: a palm or a thumb on the edge must scroll the text, not the book.
    /// </summary>
    public bool TrackTakesInput { get; set; } = true;

    /// <summary>A proportional thumb over the loaded content, with no chapter number or lines.</summary>
    public bool IsPlain
    {
        get => _isPlain;
        set
        {
            if (_isPlain == value) return;
            _isPlain = value;
            InvalidateVisual();
        }
    }

    /// <summary>Viewport height as a share of the content's, which sizes the plain thumb. 1 or more hides it.</summary>
    public double ViewportShare
    {
        get => _viewportShare;
        set
        {
            if (_viewportShare.Equals(value)) return;
            _viewportShare = value;
            if (IsPlain) InvalidateVisual();
        }
    }

    public int ThumbChapter =>ChapterRailLayout.ChapterAt(_chapters, ThumbFraction);

    public Rect ThumbRect
    {
        get
        {
            var width = IsPlain ? PlainThumbWidth : Math.Max(ThumbMinWidth, ThumbText().Width + 10 + ThumbTip + 3);
            var centre = Inset + Math.Clamp(ThumbFraction, 0, 1) * Travel;
            var height = CurrentThumbHeight;
            return new Rect(Bounds.Width - ThumbRightGap - width, centre - height / 2, width, height);
        }
    }

    /// <summary>Height at the foot of the rail that something else paints over; the held thumb stops above it.</summary>
    public double HeldBottomInset { get; set; }

    /// <summary>
    /// The thumb as painted: <see cref="ThumbRect"/>, grown while held and then kept in view at the ends of the rail.
    /// Dragging keeps working from <see cref="ThumbRect"/>.
    /// </summary>
    public Rect DrawnThumbRect
    {
        get
        {
            var thumb = ThumbRect;
            if (IsPlain || HeldProgress <= 0) return thumb;

            var width = Grown(thumb.Width, HeldThumbWidth);
            var height = Grown(thumb.Height, HeldThumbHeight);
            var bottom = Bounds.Height - Grown(0, HeldBottomInset);
            var top = Math.Max(0, Math.Min(thumb.Center.Y - height / 2, bottom - height));
            return new Rect(thumb.Right - width, top, width, height);
        }
    }

    private double Grown(double normal, double held) => normal + (held - normal) * HeldProgress;

    private double CurrentThumbHeight =>
        !IsPlain ? ThumbHeight
        : ViewportShare >= 1 ? 0
        : Math.Min(Bounds.Height, Math.Max(PlainThumbMinHeight, ViewportShare * Bounds.Height));

    // Where the thumb's centre sits at the start of its travel.
    private double Inset => IsPlain ? CurrentThumbHeight / 2 : EndInset;

    private double Travel => Math.Max(1, Bounds.Height - 2 * Inset);

    public void SetChapters(IReadOnlyList<ChapterRailLayout.Chapter> chapters)
    {
        _chapters = chapters;
        _marks = null;
        ThumbFraction = 0;
        InvalidateVisual();
    }

    /// <summary>The fraction that puts the thumb's centre at height <paramref name="y"/>.</summary>
    public double FractionAt(double y) => Math.Clamp((y - Inset) / Travel, 0, 1);

    public bool HitTest(Point point)
    {
        var onTrack = point.X >= Bounds.Width - TrackWidth && point.X <= Bounds.Width &&
                      point.Y >= 0 && point.Y <= Bounds.Height;
        return (TrackTakesInput && onTrack) || (IsRevealed && ThumbHitRect.Contains(point));
    }

    /// <summary>True when <paramref name="point"/> is within the thumb's (enlarged) touch area.</summary>
    public bool HitTestThumb(Point point) => ThumbHitRect.Contains(point);

    private Rect ThumbHitRect
    {
        get
        {
            var thumb = ThumbRect;
            if (thumb.Height <= 0) return thumb;
            // Touch-friendly: at least TouchTargetSize tall, centred on the thumb, and reaching the screen edge.
            var height = Math.Max(thumb.Height, TouchTargetSize);
            var left = IsPlain
                ? Bounds.Width - PlainThumbHitWidth
                : thumb.Left - ThumbHitSlopX;
            return new Rect(left, thumb.Center.Y - height / 2, Bounds.Width - left, height);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _marks = null;
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Height <= 0) return;

        var thumb = ThumbRect;
        if (IsPlain)
        {
            if (thumb.Height > 0 && MarkBrush is { } grey)
                context.DrawRectangle(grey, null, thumb, PlainThumbWidth / 2, PlainThumbWidth / 2);
            return;
        }

        if (ShowMarks)
        {
            DrawCurtain(context);
            DrawMarks(context);
        }

        DrawThumb(context, DrawnThumbRect);
    }

    // Clear on the text side, nearly solid where the numbers and lines sit.
    private void DrawCurtain(DrawingContext context)
    {
        if (CurtainBrush is not ISolidColorBrush { Color: var page }) return;

        GradientStop Stop(byte alpha, double offset) => new(new Color(alpha, page.R, page.G, page.B), offset);
        var fade = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { Stop(0, 0), Stop(0xD9, 0.85), Stop(0xF2, 1) },
        };
        context.FillRectangle(fade, new Rect(Bounds.Size));
    }

    private void DrawMarks(DrawingContext context)
    {
        if (MarkBrush is not { } brush) return;

        _marks ??= ChapterRailLayout.Build(_chapters, EndInset, Travel);

        foreach (var mark in _marks)
        {
            var length = mark.Labelled ? 11 : 6;
            context.FillRectangle(brush, new Rect(Bounds.Width - 4 - length, mark.Y, length, 1));

            // Numbers under the thumb are drawn too: it is painted afterwards and simply covers them.
            if (!mark.Labelled) continue;

            var text = Text(mark.Number, 10.5, FontWeight.Normal, brush);
            context.DrawText(text, new Point(Bounds.Width - 19 - text.Width, mark.Y - text.Height / 2));
        }
    }

    // A pill with a point on its right, the point resting on the track.
    private void DrawThumb(DrawingContext context, Rect r)
    {
        var radius = Grown(ThumbRadius, HeldThumbRadius);
        var tip = Grown(ThumbTip, HeldThumbTip);
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(r.Left + radius, r.Top), true);
            g.LineTo(new Point(r.Right - tip, r.Top));
            g.LineTo(new Point(r.Right, r.Center.Y));
            g.LineTo(new Point(r.Right - tip, r.Bottom));
            g.LineTo(new Point(r.Left + radius, r.Bottom));
            g.ArcTo(new Point(r.Left, r.Bottom - radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(r.Left, r.Top + radius));
            g.ArcTo(new Point(r.Left + radius, r.Top), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            g.EndFigure(true);
        }

        context.DrawGeometry(ThumbBrush, null, shape);

        var text = ThumbText(Grown(ThumbTextSize, HeldThumbTextSize));
        var centre = Grown((r.Width - tip) / 2 + 2, HeldNumberSlot / 2);
        context.DrawText(text, new Point(r.Left + centre - text.Width / 2, r.Center.Y - text.Height / 2));
    }

    private FormattedText ThumbText(double size = ThumbTextSize) =>
        Text(ThumbChapter, size, FontWeight.SemiBold, ThumbTextBrush ?? Brushes.White);

    private static FormattedText Text(int number, double size, FontWeight weight, IBrush brush) =>
        new(number > 0 ? number.ToString(CultureInfo.CurrentCulture) : "", CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, brush);
}
