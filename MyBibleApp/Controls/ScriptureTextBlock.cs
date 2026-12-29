using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MyBibleApp.Models;
using MyBibleApp.Services;
using MyBibleApp.Typography;

namespace MyBibleApp.Controls;

/// <summary>
/// Draws one scripture paragraph as <see cref="ParagraphLayouter"/> sets it (layout engine v5+), with its footnote chips
/// in a gutter right of the text. A tap on a cross reference raises <see cref="CrossReferenceBlock.ReferenceClickedEvent"/>;
/// a long press opens the text for selection. The font is the inherited <see cref="TextElement.FontFamilyProperty"/>.
/// </summary>
/// <remarks>Needs a finite width. The reader recycles these and can hold hundreds, so what only some of them need is made on first use.</remarks>
public class ScriptureTextBlock : Control
{
    private const double MoveCancelThreshold = 8;
    private static readonly TimeSpan LongPressDuration = TimeSpan.FromMilliseconds(450);

    public static readonly StyledProperty<BibleParagraph?> ParagraphProperty =
        AvaloniaProperty.Register<ScriptureTextBlock, BibleParagraph?>(nameof(Paragraph));

    public static readonly StyledProperty<double> GutterWidthProperty =
        AvaloniaProperty.Register<ScriptureTextBlock, double>(nameof(GutterWidth));

    public static readonly StyledProperty<IBrush> TextBrushProperty =
        AvaloniaProperty.Register<ScriptureTextBlock, IBrush>(nameof(TextBrush), Brushes.Black);

    public static readonly StyledProperty<IBrush> MutedBrushProperty =
        AvaloniaProperty.Register<ScriptureTextBlock, IBrush>(nameof(MutedBrush), Brushes.Gray);

    public static readonly StyledProperty<IBrush> LightBrushProperty =
        AvaloniaProperty.Register<ScriptureTextBlock, IBrush>(nameof(LightBrush), Brushes.Gray);

    public static readonly StyledProperty<IBrush> RuleBrushProperty =
        AvaloniaProperty.Register<ScriptureTextBlock, IBrush>(nameof(RuleBrush), Brushes.Gray);

    /// <summary>Bubbles when a footnote chip is tapped.</summary>
    public static readonly RoutedEvent<FootnoteClickedEventArgs> FootnoteClickedEvent =
        RoutedEvent.Register<ScriptureTextBlock, FootnoteClickedEventArgs>("FootnoteClicked", RoutingStrategies.Bubble);

    private static Cursor? _handCursor;

    private readonly List<Button> _chips = [];

    // What Layout was made from.
    private BibleParagraph? _layoutParagraph;
    private double _layoutWidth;
    private ReadingTextStyle? _layoutStyle;

    // The press being followed, if any. Positions are relative to _pressRoot, which does not scroll.
    private TopLevel? _pressRoot;
    private IPointer? _pressPointer;
    private Point _pressPoint;
    private ReferenceSegment? _pressedReference;

    private DispatcherTimer? _longPressTimer;
    private Flyout? _selectionFlyout;
    private SelectableTextBlock? _selectionTextBlock;

    static ScriptureTextBlock()
    {
        AffectsMeasure<ScriptureTextBlock>(ParagraphProperty, GutterWidthProperty, TextBrushProperty, MutedBrushProperty,
            LightBrushProperty, RuleBrushProperty, TextElement.FontFamilyProperty);
        // Also covers a brush that changes its own colour.
        AffectsRender<ScriptureTextBlock>(TextBrushProperty, MutedBrushProperty, LightBrushProperty, RuleBrushProperty);
    }

    public BibleParagraph? Paragraph
    {
        get => GetValue(ParagraphProperty);
        set => SetValue(ParagraphProperty, value);
    }

    /// <summary>Width kept free for footnote chips, right of the text.</summary>
    public double GutterWidth
    {
        get => GetValue(GutterWidthProperty);
        set => SetValue(GutterWidthProperty, value);
    }

    public IBrush TextBrush
    {
        get => GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    public IBrush MutedBrush
    {
        get => GetValue(MutedBrushProperty);
        set => SetValue(MutedBrushProperty, value);
    }

    public IBrush LightBrush
    {
        get => GetValue(LightBrushProperty);
        set => SetValue(LightBrushProperty, value);
    }

    public IBrush RuleBrush
    {
        get => GetValue(RuleBrushProperty);
        set => SetValue(RuleBrushProperty, value);
    }

    /// <summary>What is drawn. Null until measured, and without a paragraph.</summary>
    public ParagraphLayout? Layout { get; private set; }

    // ── Layout and drawing ───────────────────────────────────────────────────

    protected override Size MeasureOverride(Size availableSize)
    {
        UpdateLayout(Math.Max(0, availableSize.Width - GutterWidth));
        foreach (var chip in _chips)
        {
            chip.Measure(new Size(GutterWidth, ParagraphLayouter.FootnotePitch));
        }

        return new Size(availableSize.Width, Layout?.Height ?? 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Layout is { } layout)
        {
            var y = layout.ContentBottom - _chips.Count * ParagraphLayouter.FootnotePitch;
            foreach (var chip in _chips)
            {
                chip.Arrange(new Rect(_layoutWidth, y, chip.DesiredSize.Width, ParagraphLayouter.FootnotePitch));
                y += ParagraphLayouter.FootnotePitch;
            }
        }

        return finalSize;
    }

    private void UpdateLayout(double textWidth)
    {
        var paragraph = Paragraph;
        var style = new ReadingTextStyle(GetValue(TextElement.FontFamilyProperty), TextBrush, MutedBrush, LightBrush, RuleBrush);
        if (ReferenceEquals(paragraph, _layoutParagraph) && textWidth == _layoutWidth && style == _layoutStyle)
        {
            return;
        }

        DisposeLines();
        Layout = paragraph is null ? null : ParagraphLayouter.Layout(paragraph, textWidth, style);
        (_layoutParagraph, _layoutWidth, _layoutStyle) = (paragraph, textWidth, style);
        InvalidateVisual();
    }

    private void DisposeLines()
    {
        if (Layout is not { } old)
        {
            return;
        }

        old.ChapterNumber?.Line.Dispose();
        foreach (var line in old.Lines)
        {
            line.Line.Dispose();
        }
    }

    public override void Render(DrawingContext context)
    {
        // Makes the whole row take the pointer, not only the letters.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Layout is not { } layout)
        {
            return;
        }

        foreach (var rule in layout.Rules)
        {
            context.FillRectangle(RuleBrush, rule);
        }

        layout.ChapterNumber?.Line.Draw(context, layout.ChapterNumber.Origin);
        foreach (var (line, origin) in layout.Lines)
        {
            line.Draw(context, origin);
        }
    }

    // ── Content changes ──────────────────────────────────────────────────────

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ParagraphProperty)
        {
            EndPress();
            ClearValue(CursorProperty);
            UpdateChips();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        EndPress();
    }

    private void UpdateChips()
    {
        var footnotes = Paragraph?.Footnotes ?? [];
        while (_chips.Count > footnotes.Count)
        {
            var chip = _chips[^1];
            _chips.RemoveAt(_chips.Count - 1);
            VisualChildren.Remove(chip);
            LogicalChildren.Remove(chip);
        }

        for (var i = 0; i < footnotes.Count; i++)
        {
            if (i == _chips.Count)
            {
                var chip = new Button { Classes = { "footnote-gutter-chip" } };
                chip.Click += OnChipClick;
                _chips.Add(chip);
                LogicalChildren.Add(chip);
                VisualChildren.Add(chip);
            }

            _chips[i].DataContext = footnotes[i];
            _chips[i].Content = footnotes[i].Marker;
        }
    }

    private void OnChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BibleFootnote footnote } chip)
        {
            RaiseEvent(new FootnoteClickedEventArgs(FootnoteClickedEvent, footnote, chip));
        }
    }

    // ── Taps and long presses ────────────────────────────────────────────────
    //
    // The reader's list takes the mouse capture on every press, to scroll by dragging. So a press is followed at the
    // window, and nothing here captures the pointer or marks an event handled: every pan still reaches the reader.

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        EndPress();
        if (Layout is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || TopLevel.GetTopLevel(this) is not { } root)
        {
            return;
        }

        _pressRoot = root;
        _pressPointer = e.Pointer;
        _pressPoint = e.GetPosition(root);
        _pressedReference = ReferenceAt(e.GetPosition(this));
        root.AddHandler(PointerMovedEvent, OnRootPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(PointerReleasedEvent, OnRootPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);

        if (_longPressTimer is null)
        {
            _longPressTimer = new DispatcherTimer { Interval = LongPressDuration };
            _longPressTimer.Tick += OnLongPressTimerTick;
        }

        _longPressTimer.Start();
    }

    private void OnRootPointerMoved(object? sender, PointerEventArgs e)
    {
        // A button that is up without a release seen here means the release went elsewhere.
        if (e.Pointer == _pressPointer && (HasMovedAway(e) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
        {
            EndPress();
        }
    }

    private void OnRootPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _pressPointer)
        {
            return;
        }

        var reference = HasMovedAway(e) ? null : _pressedReference;
        EndPress();
        if (reference is not null)
        {
            RaiseEvent(new CrossRefClickedEventArgs(CrossReferenceBlock.ReferenceClickedEvent,
                reference.BookCode, reference.Chapter, reference.Verse));
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        // The list taking the mouse is not the end of the press. Anything else is: a touch pan, a pen stroke, a cancel.
        var takenByList = e.Pointer.Type == PointerType.Mouse
            && e.Pointer.Captured is Visual taker && taker.IsVisualAncestorOf(this);
        if (e.Pointer == _pressPointer && !takenByList)
        {
            EndPress();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Layout is { Links.Count: > 0 })
        {
            SetCurrentValue(CursorProperty, ReferenceAt(e.GetPosition(this)) is null
                ? null
                : _handCursor ??= new Cursor(StandardCursorType.Hand));
        }
    }

    private bool HasMovedAway(PointerEventArgs e)
    {
        var moved = e.GetPosition(_pressRoot) - _pressPoint;
        return Math.Abs(moved.X) > MoveCancelThreshold || Math.Abs(moved.Y) > MoveCancelThreshold;
    }

    private ReferenceSegment? ReferenceAt(Point point) =>
        Layout?.Links.FirstOrDefault(link => link.Bounds.Contains(point))?.Reference;

    private void EndPress()
    {
        _longPressTimer?.Stop();
        _pressRoot?.RemoveHandler(PointerMovedEvent, OnRootPointerMoved);
        _pressRoot?.RemoveHandler(PointerReleasedEvent, OnRootPointerReleased);
        _pressRoot = null;
        _pressPointer = null;
        _pressedReference = null;
    }

    private void OnLongPressTimerTick(object? sender, EventArgs e)
    {
        EndPress();
        ShowSelectionFlyout();
    }

    private void ShowSelectionFlyout()
    {
        _selectionTextBlock ??= new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = ParagraphLayouter.BodySize,
            LineHeight = ParagraphLayouter.LineHeight
        };
        _selectionTextBlock.Text = Paragraph?.Text;
        _selectionTextBlock.FontFamily = GetValue(TextElement.FontFamilyProperty);
        _selectionTextBlock.Foreground = TextBrush;

        _selectionFlyout ??= new Flyout
        {
            Placement = PlacementMode.Bottom,
            Content = new Border
            {
                MaxWidth = 520,
                MaxHeight = 320,
                Padding = new Thickness(10),
                Child = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = _selectionTextBlock
                }
            }
        };
        _selectionFlyout.ShowAt(this);
    }

    // ── Screen readers ───────────────────────────────────────────────────────

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ScriptureTextBlock owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        protected override string? GetNameCore() => owner.Paragraph switch
        {
            null => null,
            { ChapterDropCap: { } chapter } paragraph => $"{chapter} {paragraph.Text}",
            var paragraph => paragraph.Text
        };
    }
}

/// <summary>Event args carried by <see cref="ScriptureTextBlock.FootnoteClickedEvent"/>.</summary>
public sealed class FootnoteClickedEventArgs(RoutedEvent routedEvent, BibleFootnote footnote, Control anchor)
    : RoutedEventArgs(routedEvent)
{
    public BibleFootnote Footnote { get; } = footnote;

    /// <summary>The chip that was tapped, to place a flyout at.</summary>
    public Control Anchor { get; } = anchor;
}
