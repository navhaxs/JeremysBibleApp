using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Helpers;
using MyBibleApp.PanZoom;
using MyBibleApp.Services;
using MyBibleApp.ViewModels;

namespace MyBibleApp.Views;

public class ChapterNavigationEventArgs : EventArgs
{
    public string BookCode { get; }
    public int Chapter { get; }

    public ChapterNavigationEventArgs(string bookCode, int chapter)
    {
        BookCode = bookCode;
        Chapter = chapter;
    }
}

public partial class BibleReadingView : UserControl
{
    // Raised when the user taps the close button.
    public event EventHandler? CloseRequested;

    // Raised when the user requests navigation to a specific chapter.
    public event EventHandler<ChapterNavigationEventArgs>? ChapterNavigationRequested;

    private TextBlock? _progressSummary;
    private Grid? _booksGrid;
    private PanZoomView? _panZoom;

    public BibleReadingView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _progressSummary = this.FindControl<TextBlock>("ProgressSummary");
        _booksGrid = this.FindControl<Grid>("BooksGrid");
        _panZoom = this.FindControl<PanZoomView>("PanZoom");

        _panZoom!.LayoutUpdated += (_, _) => UpdateBooksGridWidth();

        UpdateProgressSummary();

        if (_panZoom.InnerScrollViewer is { } sv) InitRail(sv);

        // Refresh the summary when LastUpdated is set by the async load.
        if (DataContext is BibleReadingViewModel vm)
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(BibleReadingViewModel.LastUpdated))
                    UpdateProgressSummary();
            };

        // Listen for the bubbling routed event from any ChapterGridControl
        AddHandler(ChapterGridControl.ChapterCellClickedEvent, OnChapterCellClicked);

        // The user taking over (touch, click, wheel) cancels a smooth scroll in progress.
        AddHandler(PointerPressedEvent, (_, _) => CancelScrollAnimation(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, (_, _) => CancelScrollAnimation(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    // ── Progress label ────────────────────────────────────────────────────────

    private void UpdateProgressSummary()
    {
        if (_progressSummary == null || DataContext is not BibleReadingViewModel vm) return;

        var allBooks   = vm.OtBooks.Concat(vm.NtBooks).ToList();
        var totalChaps = allBooks.Sum(b => b.Chapters.Count);
        var readChaps  = allBooks.Sum(b => b.Chapters.Count(c => c.IsRead));

        var summary = $"{readChaps} of {totalChaps} chapters read";
        if (vm.LastUpdated.HasValue)
            summary += $" · Updated {vm.LastUpdated.Value:MMM d, yyyy}";

        _progressSummary.Text = summary;
    }

    // ── Chapter cell click → show flyout ──────────────────────────────────────

    private void OnChapterCellClicked(object? sender, ChapterCellClickedEventArgs e)
    {
        var cell = e.Cell;
        var grid = e.SourceGrid;

        // Find the book name for display
        var bookName = cell.BookCode;
        if (DataContext is BibleReadingViewModel vm)
        {
            var book = vm.OtBooks.Concat(vm.NtBooks)
                .FirstOrDefault(b => b.Code == cell.BookCode);
            if (book != null) bookName = book.Name;
        }

        var goToButton = new Button
        {
            Content = $"Go to {bookName} {cell.Number}",
            Classes = { "flyout-item" }
        };

        var markReadLabel = cell.IsRead ? "Mark as unread" : "Mark as read";
        var markReadButton = new Button
        {
            Content = markReadLabel,
            Classes = { "flyout-item" }
        };

        var panel = new StackPanel { MinWidth = 160 };
        panel.Children.Add(goToButton);
        panel.Children.Add(markReadButton);

        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            HorizontalOffset = e.CellRect.X,
            VerticalOffset = e.CellRect.Bottom - grid.Bounds.Height,
            Content = panel
        };

        goToButton.Click += (_, _) =>
        {
            flyout.Hide();
            ChapterNavigationRequested?.Invoke(this,
                new ChapterNavigationEventArgs(cell.BookCode, cell.Number));
        };

        markReadButton.Click += (_, _) =>
        {
            cell.IsRead = !cell.IsRead;
            flyout.Hide();
            if (DataContext is BibleReadingViewModel vmInner)
                _ = vmInner.SaveAsync();
            UpdateProgressSummary();
        };

        flyout.ShowAt(grid);
    }

    // ── Debug refresh ─────────────────────────────────────────────────────────

    private void OnDebugRefreshClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is BibleReadingViewModel vm)
            _ = vm.RefreshSyncDebugInfoAsync();
    }

    private void OnDebugSyncNowClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is BibleReadingViewModel vm)
            vm.AppVM.ForceSync();
    }

    // ── Responsive width ──────────────────────────────────────────────────────

    private const double MinBooksGridWidth = 600;

    private void UpdateBooksGridWidth()
    {
        if (_booksGrid == null || _panZoom == null) return;

        // Bounds (PanZoomView's own outer size, from its parent) rather than the inner
        // ScrollViewer's Viewport: Viewport shrinks/grows depending on whether the vertical
        // scrollbar is currently shown, and scrollbar visibility itself depends on zoom — using
        // Viewport here made "natural" (unscaled) width a moving target that could change out
        // from under PanZoomView's last-computed extent right as a zoom-out crossed the
        // threshold where the scrollbar disappears, permanently desyncing the two and leaving
        // the ScrollViewer believing there was nothing left to scroll.
        // The vertical scrollbar sits beside the viewport, not over it, so its width is reserved
        // too — always, whether or not it is showing, to keep this width constant across zoom.
        var scrollBarWidth = this.TryFindResource("ScrollBarThickness", ActualThemeVariant, out var thickness)
                             && thickness is double t
            ? t
            : 0;
        var availableWidth = _panZoom.Bounds.Width - scrollBarWidth;
        if (availableWidth <= 0) return;
        var hMargin = _booksGrid.Margin.Left + _booksGrid.Margin.Right;
        var newWidth = Math.Max(MinBooksGridWidth, availableWidth - hMargin);
        if (Math.Abs(newWidth - _booksGrid.Width) < 0.5) return;
        _booksGrid.Width = newWidth;
    }

    // ── Scroll to current passage ─────────────────────────────────────────────

    private void OnScrollToCurrentClick(object? sender, RoutedEventArgs e)
    {
        var scrollViewer = _panZoom?.InnerScrollViewer;
        if (scrollViewer == null) return;

        foreach (var grid in this.GetVisualDescendants().OfType<ChapterGridControl>())
        {
            var cellRect = grid.GetCurrentChapterCellRect();
            if (cellRect == null) continue;

            var cellCenter = new Point(
                cellRect.Value.X + cellRect.Value.Width / 2,
                cellRect.Value.Y + cellRect.Value.Height / 2);

            // Translate the cell centre straight into the scroll content's own space (zoom included). That does
            // not depend on the current offset, so it gives the same answer however often it is clicked and
            // wherever a running scroll happens to be. (Translating to the ScrollViewer and adding Offset
            // double-counts any movement the layout has not caught up with yet.)
            if (scrollViewer.Content is not Visual content) return;
            var pt = grid.TranslatePoint(cellCenter, content);
            if (pt == null) return;

            // Whole pixels, so a repeat click lands on exactly the same offset.
            var contentX = Math.Round(pt.Value.X);
            var contentY = Math.Round(pt.Value.Y);

            var maxX = Math.Max(0, scrollViewer.Extent.Width - scrollViewer.Viewport.Width);
            var maxY = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
            var targetOffset = new Vector(
                Math.Round(Math.Clamp(contentX - scrollViewer.Viewport.Width / 2, 0, maxX)),
                Math.Round(Math.Clamp(contentY - scrollViewer.Viewport.Height / 2, 0, maxY)));

            // A fling still coasting from the last swipe would otherwise carry on and drag the view away
            // from the chapter we are scrolling to. End the coast without holding an offset (the animation
            // below owns the offset now).
            _panZoom?.StopMomentum();

            // Ripple once the scroll has finished, so the rings land on the cell's final position.
            var target = grid;
            var rect = cellRect.Value;
            AnimateScrollTo(scrollViewer, targetOffset, () => PlayRipple(target, rect));
            return;
        }
    }

    // ── Floating scrollbar ────────────────────────────────────────────────────
    // The reader's plain (proportional) ChapterScrollRail, driven by the PanZoom's ScrollViewer.

    private const int RailIdleMs = 1500;
    private ChapterScrollRail? _rail;
    private DispatcherTimer? _railFadeTimer;
    private bool _railPressed;
    private bool _railDragging;
    private double _railPressY;
    private double _railGrabOffset;

    private void InitRail(ScrollViewer scrollViewer)
    {
        _rail = this.FindControl<ChapterScrollRail>("ReadingRail");
        if (_rail == null) return;

        _rail.TrackTakesInput = PlatformHelper.IsDesktop;
        _railFadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RailIdleMs) };
        _railFadeTimer.Tick += (_, _) =>
        {
            _railFadeTimer.Stop();
            // Stay up while the pointer is on it or it is being dragged.
            if (_railPressed || (PlatformHelper.IsDesktop && _rail.IsPointerOver))
            {
                _railFadeTimer.Start();
                return;
            }
            _rail.IsRevealed = false;
        };

        scrollViewer.ScrollChanged += (_, _) => SyncRail(scrollViewer);
        SyncRail(scrollViewer);
    }

    private void SyncRail(ScrollViewer sv)
    {
        if (_rail == null) return;

        var max = sv.Extent.Height - sv.Viewport.Height;
        _rail.ViewportShare = sv.Extent.Height > 0 ? sv.Viewport.Height / sv.Extent.Height : 1;
        if (!_railDragging)
            _rail.ThumbFraction = max > 0 ? Math.Clamp(sv.Offset.Y / max, 0, 1) : 0;

        // Only a scroll the user (or the smooth scroll) causes reveals it, not the first layout pass.
        if (_rail.ViewportShare < 1 && sv.Offset.Y != _lastRailOffsetY)
            ShowRail();
        _lastRailOffsetY = sv.Offset.Y;
    }

    private double _lastRailOffsetY;

    private void ShowRail()
    {
        if (_rail == null) return;
        _rail.IsRevealed = true;
        _railFadeTimer?.Stop();
        _railFadeTimer?.Start();
    }

    private void ScrollToRailFraction(double fraction)
    {
        var sv = _panZoom?.InnerScrollViewer;
        if (sv == null) return;
        var max = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
        sv.Offset = new Vector(sv.Offset.X, fraction * max);
    }

    private void OnRailPointerEntered(object? sender, PointerEventArgs e)
    {
        if (PlatformHelper.IsDesktop) ShowRail();
    }

    private void OnRailPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_rail == null) return;
        var p = e.GetPosition(_rail);
        var thumb = _rail.ThumbRect;
        _railPressed = true;
        _railPressY = p.Y;
        // Grabbed by the thumb it moves with the pointer; pressed on the track it comes to the pointer.
        _railGrabOffset = p.Y >= thumb.Top && p.Y <= thumb.Bottom ? p.Y - thumb.Center.Y : 0;
        e.Pointer.Capture(_rail);
        ShowRail();
        e.Handled = true;
    }

    private void OnRailPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_railPressed || _rail == null) return;
        var y = e.GetPosition(_rail).Y;
        if (!_railDragging)
        {
            if (Math.Abs(y - _railPressY) < 8) return; // a press moves nothing until dragged
            _railDragging = true;
            CancelScrollAnimation();
            _panZoom?.StopMomentum();
        }

        var fraction = _rail.FractionAt(y - _railGrabOffset);
        _rail.ThumbFraction = fraction;
        ScrollToRailFraction(fraction);
        ShowRail();
        e.Handled = true;
    }

    private void OnRailPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_railPressed) return;
        EndRailPress();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnRailPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndRailPress();

    private void EndRailPress()
    {
        _railPressed = false;
        _railDragging = false;
        if (_panZoom?.InnerScrollViewer is { } sv) SyncRail(sv);
        ShowRail();
    }

    // ── Smooth scroll ─────────────────────────────────────────────────────────

    private int _scrollAnimationId; // bumped to cancel a running animation
    private TimeSpan? _scrollAnimStart;

    private void CancelScrollAnimation() => _scrollAnimationId++;

    private void AnimateScrollTo(ScrollViewer sv, Vector target, Action onDone)
    {
        var id = ++_scrollAnimationId;
        var from = sv.Offset;
        var distance = (target - from).Length;

        // Same curve as a finger fling (FlingPhysics, tuned by FlingTuning): leaves at speed and decelerates to
        // rest exactly on the target. Longer trips take longer, as a harder flick would.
        if (distance < 1 || Fling.ToDistance(distance) is not { } fling ||
            TopLevel.GetTopLevel(this) is not { } top)
        {
            sv.Offset = target;
            Dispatcher.UIThread.Post(onDone, DispatcherPriority.Loaded);
            return;
        }

        _scrollAnimStart = null;

        void Frame(TimeSpan now)
        {
            if (id != _scrollAnimationId) return; // cancelled or superseded
            _scrollAnimStart ??= now;
            var seconds = (now - _scrollAnimStart.Value).TotalSeconds;
            var progress = fling.DistanceAt(seconds) / fling.TotalDistance;
            sv.Offset = from + (target - from) * progress;

            if (seconds < fling.Duration) top.RequestAnimationFrame(Frame);
            else onDone();
        }

        top.RequestAnimationFrame(Frame);
    }

    private void PlayRipple(ChapterGridControl grid, Rect cellRect)
    {
        var ripple = this.FindControl<RippleOverlay>("Ripple");
        if (ripple == null) return;

        // Translate through the transforms so pan and zoom are included; the overlay is not zoomed.
        // Asked again every frame, so the rings follow the cell if the user scrolls while they play.
        (Point, double)? Locate()
        {
            // The cell's place inside the grid is re-read too: a resize changes the column count and reflows it.
            var rect = grid.GetCurrentChapterCellRect() ?? cellRect;
            var center = grid.TranslatePoint(rect.Center, ripple);
            var corner = grid.TranslatePoint(rect.BottomRight, ripple);
            var origin = grid.TranslatePoint(rect.TopLeft, ripple);
            if (center == null || corner == null || origin == null) return null;
            return (center.Value, Math.Max(corner.Value.X - origin.Value.X, corner.Value.Y - origin.Value.Y));
        }

        var brush = this.TryFindResource("M3PrimaryBrush", ActualThemeVariant, out var b) && b is IBrush ib
            ? ib
            : Brushes.DodgerBlue;
        ripple.Start(Locate, brush);
    }

    // ── Close ─────────────────────────────────────────────────────────────────

    private void OnCloseButtonClick(object? sender, RoutedEventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);
}
