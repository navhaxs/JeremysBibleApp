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
/// The control is much wider than what takes input: only the track (an unpainted strip at the right edge) and the
/// thumb are hit-testable, so text and footnote chips under the rest stay tappable.
/// </summary>
public sealed class ChapterScrollRail : Control, ICustomHitTest
{
    public const double TrackWidth = 12;
    private const double ThumbHeight = 28;
    private const double ThumbMinWidth = 40;
    private const double ThumbTip = 11;
    private const double ThumbRightGap = 3;
    // Positions run between these insets so the thumb is fully visible at both ends.
    private const double EndInset = ThumbHeight / 2;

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

    private IReadOnlyList<ChapterRailLayout.Chapter> _chapters = [];
    private IReadOnlyList<ChapterRailLayout.Mark>? _marks;

    private bool _isRevealed;

    public ChapterScrollRail() => Opacity = 0;

    static ChapterScrollRail()
    {
        AffectsRender<ChapterScrollRail>(ThumbFractionProperty, ShowMarksProperty, ThumbBrushProperty,
            ThumbTextBrushProperty, MarkBrushProperty, CurtainBrushProperty);
    }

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

    public int ThumbChapter => ChapterRailLayout.ChapterAt(_chapters, ThumbFraction);

    public Rect ThumbRect
    {
        get
        {
            var width = Math.Max(ThumbMinWidth, ThumbText().Width + 10 + ThumbTip + 3);
            var centre = EndInset + Math.Clamp(ThumbFraction, 0, 1) * Travel;
            return new Rect(Bounds.Width - ThumbRightGap - width, centre - ThumbHeight / 2, width, ThumbHeight);
        }
    }

    private double Travel => Math.Max(1, Bounds.Height - 2 * EndInset);

    public void SetChapters(IReadOnlyList<ChapterRailLayout.Chapter> chapters)
    {
        _chapters = chapters;
        _marks = null;
        ThumbFraction = 0;
        InvalidateVisual();
    }

    /// <summary>The book fraction under a pointer at height <paramref name="y"/>.</summary>
    public double FractionAt(double y) => Math.Clamp((y - EndInset) / Travel, 0, 1);

    public bool HitTest(Point point)
    {
        var onTrack = point.X >= Bounds.Width - TrackWidth && point.X <= Bounds.Width &&
                      point.Y >= 0 && point.Y <= Bounds.Height;
        return onTrack || (IsRevealed && ThumbRect.Contains(point));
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
        if (ShowMarks)
        {
            DrawCurtain(context);
            DrawMarks(context, thumb);
        }

        DrawThumb(context, thumb);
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
            GradientStops = { Stop(0, 0), Stop(0xD9, 0.45), Stop(0xF2, 1) },
        };
        context.FillRectangle(fade, new Rect(Bounds.Size));
    }

    private void DrawMarks(DrawingContext context, Rect thumb)
    {
        if (MarkBrush is not { } brush) return;

        _marks ??= ChapterRailLayout.Build(_chapters, EndInset, Travel);

        foreach (var mark in _marks)
        {
            var length = mark.Labelled ? 11 : 6;
            context.FillRectangle(brush, new Rect(Bounds.Width - 4 - length, mark.Y, length, 1));

            // A number the thumb is sitting on would only peek out around it.
            if (!mark.Labelled || Math.Abs(mark.Y - thumb.Center.Y) < ChapterRailLayout.LabelGap) continue;

            var text = Text(mark.Number, 10.5, FontWeight.Normal, brush);
            context.DrawText(text, new Point(Bounds.Width - 19 - text.Width, mark.Y - text.Height / 2));
        }
    }

    // A pill with a point on its right, the point resting on the track.
    private void DrawThumb(DrawingContext context, Rect r)
    {
        const double radius = 8;
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(r.Left + radius, r.Top), true);
            g.LineTo(new Point(r.Right - ThumbTip, r.Top));
            g.LineTo(new Point(r.Right, r.Center.Y));
            g.LineTo(new Point(r.Right - ThumbTip, r.Bottom));
            g.LineTo(new Point(r.Left + radius, r.Bottom));
            g.ArcTo(new Point(r.Left, r.Bottom - radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(r.Left, r.Top + radius));
            g.ArcTo(new Point(r.Left + radius, r.Top), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            g.EndFigure(true);
        }

        context.DrawGeometry(ThumbBrush, null, shape);

        var text = ThumbText();
        context.DrawText(text, new Point(r.Left + (r.Width - ThumbTip - text.Width) / 2 + 2, r.Center.Y - text.Height / 2));
    }

    private FormattedText ThumbText() => Text(ThumbChapter, 14, FontWeight.SemiBold, ThumbTextBrush ?? Brushes.White);

    private static FormattedText Text(int number, double size, FontWeight weight, IBrush brush) =>
        new(number > 0 ? number.ToString(CultureInfo.CurrentCulture) : "", CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, brush);
}
