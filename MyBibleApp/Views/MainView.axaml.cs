using System;
using System.Globalization;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Collections;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Helpers;
using MyBibleApp.Models;
using MyBibleApp.Services;
using MyBibleApp.ViewModels;
using Color = Avalonia.Media.Color;

namespace MyBibleApp.Views;

public partial class MainView : UserControl
{
    private readonly Flyout _footnoteFlyout;
    private readonly SelectableTextBlock _footnoteTextBlock;
    private ListBox? _paragraphList;
    private ToggleButton? _annotationToggle;
    private Button? _appMenuButton;
    private StackPanel? _themeSwatchPanel;
    private WrapPanel? _readingFontPanel;
    private TextBlock? _textSizeValue, _lineSpacingValue;
    private Button? _textSmallerButton, _textLargerButton, _spacingTighterButton, _spacingLooserButton;
    private Button? _readingSizeResetButton;
    private ToggleButton? _splitViewToggle;
    private Button? _headerLookupButton;
    private bool _suppressSplitEvent;
    private bool _isSecondaryPane;
    private bool _isApplyingLookupSelection;
    private Models.AppTheme _currentTheme = Models.AppTheme.LightWhite;
    private AppViewModel? _watchedAppVM;
    // Windowed paragraph loading.
    private readonly AvaloniaList<BibleParagraph> _windowedItems = [];
    private int _windowStart;   // index into _chapterGroups (0-based)
    private int _windowEnd;     // exclusive upper bound into _chapterGroups

    // Cache accurate measured heights by 1-based chapter number.
    // Populated by TrimWindowTop; used by ExtendWindowUp for accurate offset compensation.
    private readonly Dictionary<int, double> _measuredChapterHeights = new();

    // Virtual heights for all chapters in the book (0-based).
    // Initially estimated; updated to measured values as chapters are laid out.
    // Drives VirtualScrollPanel top/bottom padding so the scroll extent always
    // represents the full book height, not just the loaded window.
    private double[] _virtualHeights = Array.Empty<double>();
    private VirtualScrollPanel? _virtualScrollPanel;
    private double _topSpacerHeight;
    private double _bottomSpacerHeight;

    // Events for chapter enter/exit — AppShellView uses these to load/unload ink strokes.
    public event EventHandler<int>? ChapterEnteredWindow;
    public event EventHandler<int>? ChapterExitedWindow;

    public int WindowStart => _windowStart;   // 0-based index into _chapterGroups
    public int WindowEnd   => _windowEnd;     // exclusive

    /// <summary>
    /// True when the user has disabled cross-chapter continuous scrolling (Settings toggle).
    /// While disabled, the window is pinned to exactly one chapter with zero virtual
    /// spacers, so the ScrollViewer's own extent stops at that chapter's content and
    /// native/inertial scrolling cannot cross into an adjacent chapter.
    /// </summary>
    private bool IsInfiniteScrollDisabled =>
        DataContext is ScriptureViewModel vm && !vm.AppVM.IsInfiniteScrollEnabled;

    /// <summary>Book code of the currently loaded book, for ink store queries.</summary>
    public string CurrentBookCode =>
        (DataContext as ScriptureViewModel)?.BookCode ?? string.Empty;

    // Raised when the user taps the split-view toggle (true = split on, false = off).
    public event EventHandler<bool>? SplitToggled;

    // Raised when the user taps the My Bible Reading button.
    public event EventHandler? BibleReadingRequested;

    // Raised when the user taps the Journals button.
    public event EventHandler? JournalsRequested;

    // Surfaces ink events from the overlay canvas.
    public event EventHandler<InkStrokeEventArgs>? StrokeCompleted;
    public event EventHandler<InkStrokeRemovedEventArgs>? StrokeRemoved;

    private InkOverlayCanvas? _inkOverlay;
    private InkOverlayCanvas? _penUnderlay;
    private Grid? _inkAreaGrid;
    private ScrollViewer? _contentHScrollContainer;
    private ChapterScrollRail? _scrollRail;
    // Index in _paragraphs of each chapter group's first paragraph.
    private int[] _chapterFirstIndex = [];
    // The scroll rail fades once nothing has used it for this long.
    private const int RailIdleMs = 1500;
    private long _railLastUsedTicks;
    private bool _railFadeScheduled;
    private ScrollMinimapControl? _scrollMinimap;
    private bool _isDraggingProgressBar;
    private double _lastDragFraction;
    private bool _isPressedOnTrack;
    private double _dragStartY;
    private double _railGrabOffset; // pointer height minus thumb centre, when the drag began on the thumb
    private ScrollViewer? _paragraphScrollViewer;
    private bool _isScrollTrackingAttached;
    private bool _waitingForLayoutToAttachScrollViewer;
    private IReadOnlyList<BibleParagraph> _paragraphs = [];
    // O(1) reference-identity lookup for FindParagraphIndex, rebuilt alongside _chapterGroups
    // in RebuildChapterGroups. Must use ReferenceEqualityComparer, not default equality —
    // BibleParagraph is a record (structural Equals), and FindParagraphIndex's fallback path
    // relies on distinguishing PrepareForDisplay copies that share field values but not identity.
    private Dictionary<BibleParagraph, int>? _paragraphIndexByRef;
    // Chapter grouping built from _paragraphs on every book load.
    // _chapterGroups[i] = all paragraphs for chapter (i+1), in order.
    private List<List<BibleParagraph>> _chapterGroups = [];
    // Fast lookup: paragraph → (1-based chapter, within-chapter index).
    private Dictionary<BibleParagraph, (int Chapter, int LocalIndex)> _paragraphChapterInfo = [];

    // Chapter content positions — populated from visual tree when chapters are realized.
    private Dictionary<int, double> _chapterStartY = [];
    // Per-chapter within-chapter local tops. Only populated when chapter is in window.
    private Dictionary<int, double[]> _chapterLocalTops = [];
    private ScriptureViewModel? _subscribedVm;
    // Velocity-based chapter marker reveal
    private double _lastScrollOffset;
    private DateTime _lastScrollTime;
    private int _fastScrollCount;
    private int _scrollStopVersion;
    private const double ScrollVelocityThreshold = 3000; // pixels per second

    // Window buffer tuning — both in viewport-height multiples, both live-editable via the
    // Scroll Debug overlay (TrimThresholdInput/IdlePreloadTargetInput) so they can be tuned
    // on-device without a rebuild. Idle-preload target must stay below the trim threshold —
    // otherwise idle-preload would load chapters the very next trim check immediately evicts.
    private double _trimThresholdMultiplier = 10.0;
    private double _idlePreloadTargetMultiplier = 3.5;
    private DispatcherTimer? _idlePreloadTimer;
    private const int FastScrollCountThreshold = 3;      // consecutive fast events required

    // ── Annotation toolbar controls ──────────────────────────────────────────
    private Border? _annotationSection;
    private ToggleButton? _penModeButton;
    private ToggleButton? _highlighterModeButton;
    private ToggleButton? _eraserModeButton;
    private Button? _colorAmber;
    private Button? _colorRed;
    private Button? _colorBlue;
    private Button? _colorGreen;
    private Button? _customColorButton;
    private ToggleButton? _pointerModeButton;
    private Button? _undoButton;
    private Button? _redoButton;
    private Button? _journalsHeaderButton;
    private Border? _journalUnsavedBadge;
    private TextBlock? _activeJournalLabel;
    private ColorView? _colorPickerView;
    private Button? _activeColorSwatch;
    private bool _suppressToolbarUpdates;
    private int _activeLayoutEngineVersion = JournalLayout.CurrentVersion;
    private bool _journalActive;

    private const double LeftBufferDip = 850;   // virtual left overflow zone for pre-existing annotations
    private const double ReaderMaxWidthDip = 900; // widest reading column with no journal (desktop), margins included
    private const double RightBufferDip = 600;  // room right of the text column to write notes (mobile)
    private double _journalHomePanX;            // HScroll home: LeftBufferDip (text sits at its own padding from the left edge) when journal active, 0 otherwise
    private bool _journalHScrollNeedsReset;     // true after journal activated; cleared once offset is applied with valid Extent

    // Desktop journal mode: the reading column stays centered (no touch-drag panning like
    // mobile), so instead of a fixed left buffer, InkAreaGrid grows symmetrically only as far as
    // the loaded strokes' actual extent requires, with a visible native scrollbar covering the
    // difference. This keeps the column centered and scrollbar hidden when nothing overflows.
    private const double DesktopExtentPaddingDip = 40;

    // Palm rejection: a touch contact that lands within this radius of the pen's last known
    // position, within this grace window of its last activity, is the heel of the drawing hand
    // resting on the glass rather than a deliberate scroll — reject it without disturbing any
    // other concurrent touch (e.g. a genuine single-finger scroll from the other hand).
    private const double PalmRejectionRadiusDip = 220;
    // Pen hover (in range, not touching) also refreshes the activity time, so this only needs to
    // cover the gap after the pen leaves range — the resting hand lingers briefly.
    private static readonly TimeSpan PalmRejectionGraceWindow = TimeSpan.FromMilliseconds(1000);

    // Palm rejection, part 2: a palm that lands *before* the pen has ever touched down has no
    // pen position to compare against, so IsLikelyPalmContact can't catch it. Its contact point
    // typically drifts for the first tens of milliseconds while the digitizer settles on a
    // centroid for the (much larger than a fingertip) contact blob — easily enough to clear the
    // axis-lock threshold below and fire off an unwanted scroll before the user has done
    // anything deliberate. While annotating, absorb that settling period without scrolling and
    // re-baseline the pan-start point once it ends, so a real finger swipe still scrolls (just
    // ~100ms later) while a settling palm that then goes still triggers no scroll at all.
    private static readonly TimeSpan AnnotationTouchSettleWindow = TimeSpan.FromMilliseconds(100);

    private static readonly UiPreferencesStore _uiPrefsStore = new();
    private static bool _uiPrefsLoadStarted;
    private static double? _portraitPanX;  // null = never captured this pan yet (fall back to home pan)
    private static double? _landscapePanX; // null = never captured this pan yet (fall back to home pan)
    private static bool? _lastOrientationIsPortrait; // null = not yet determined
    // Set when orientation changes while journal is already active (process survives the
    // rotation) so the ink area re-applies the new orientation's remembered pan. Journal
    // activation (_journalHScrollNeedsReset) independently applies the same remembered-or-home
    // logic, so this flag is not the only path to a correct pan after an Android process
    // restart mid-rotation (where in-memory flip-detection state is lost).
    private static bool _pendingOrientationRestore;

    private bool _isMouseDragging;
    private Point _lastMousePosition;
    private bool _isTouchPanning;
    private bool _isTouchPanningScrollbar;
    private Point _lastTouchPosition;
    // Pointer.Id of a touch contact rejected as a palm at press time; its subsequent Moved /
    // Released events are ignored so it can never hijack _lastTouchPosition from a genuine
    // concurrent scrolling finger. Cleared when that same contact releases.
    private int? _rejectedPalmPointerId;
    // The one touch contact that owns the current pan. Other concurrent contacts (palm, resting
    // fingers) are ignored so their Move events can't overwrite _lastTouchPosition and make the
    // viewport jump by the distance between contacts.
    private int? _panPointerId;
    // Touch contacts currently down (added on press, removed on release) — lets a second
    // contact tell "owner is still on the glass" from "owner already lifted".
    private readonly HashSet<int> _downTouchIds = [];
    // A contact rejected as a palm is promoted to a real scroll if it quickly travels far: a
    // resting hand creeps slowly, a deliberate flick doesn't. Lets a finger scroll fast even
    // when it starts within the palm radius of a hovering/drawing pen.
    private Point _rejectedPalmStartPos;
    private long _rejectedPalmStartTicks;
    private const double PalmPromoteMinDistanceDip = 60;
    private const double PalmPromoteMinSpeedDipPerSec = 400;
    private const long PalmPromoteWindowMs = 300;
    private long _lastPanEventTicks;
    // A second contact may only take over the pan if the owner has been silent this long
    // (guards against a missed Released leaving the pan wedged). Long on purpose: a finger held
    // still sends no moves, and a second contact must not steal the pan from it.
    private static readonly TimeSpan PanOwnerStaleAfter = TimeSpan.FromMilliseconds(3000);
    // Teleport guard: a single move event that jumps more than this far AND implies a speed far
    // above any real finger flick (FlingTuning.MaxVelocity is 5000) is a contact-centroid jump
    // (palm landing/lifting), not a gesture. Normal fast flicks are ~80px/event at 60-120Hz and
    // never come close, so intentional quick scrolling is unaffected.
    private const double PanTeleportMinDeltaDip = 300;
    private const double PanTeleportMinSpeedPxPerSec = 10000;
    private DateTime? _touchSettleUntilUtc;
    private Point _touchSettleOrigin;
    // During the settle window a contact that has travelled this far from its press point is a
    // deliberate swipe, not a palm settling — end the window early. Without this a whole quick
    // flick (~90ms) fits inside the 100ms window and is swallowed with no scroll at all.
    private const double AnnotationTouchSettleBreakoutDip = 48;
    private Point _panStartPosition;
    private enum PanAxis { Undecided, Vertical, Horizontal }
    private PanAxis _touchPanAxis;
    // Release-velocity estimation and the fling it launches. See FlingPhysics / TouchVelocityTracker.
    private readonly TouchVelocityTracker _touchVelocity = new();
    private readonly TouchVelocityTracker _touchVelocityX = new();   // same samples, horizontal axis
    private bool _flingHorizontal;   // the motion in _fling scrolls ContentHScrollContainer instead of the text
    // Whether this gesture's samples use the OS event timestamps (accurate) or the wall clock (fallback when the
    // platform's timestamps are missing or on an unrelated clock). Decided once at press, never mixed mid-gesture.
    private bool _touchUseEventTime;
    private long _lastVelocitySampleMs;
    private IScrollMotion? _fling;   // whatever the frame loop is animating: a touch fling or a keyboard glide
    private bool _flingFrameQueued;
    private long _flingLastTimestamp;
    private int _flingFrameCount;
    private Border? _leftMarginTouchZone;
    private Border? _rightMarginTouchZone;
    private bool _suppressReaderProgressSync;
    private bool _suppressScrollEventsForTabSwitch;
    private double? _pendingScrollRestoreY;
    private int _scrollRestoreRetries;
    private bool _isAdjustingWindow;
    private int _windowCheckVersion;
    private bool _immediateExtendPending;
    // Deferred top-extend compensation: applied in OnParagraphListLayoutUpdated to avoid
    // racing the inertia timer (which fires at higher dispatch priority than Loaded).
    // ExtendWindowUp refuses to re-fire while this is pending (see ExtendWindowUp), so
    // at most one up-extend's compensation is ever outstanding — a second up-extend
    // before layout settles used to overwrite this baseline and silently drop the
    // first extend's compensation, causing the scroll position to jump once layout
    // caught up. That race is the leading suspect for real-device jump reports.
    //
    // Anchored (not extent-delta) compensation: rich-text paragraphs can take more than
    // one layout pass to settle their wrapped height, so a single Extent.Height snapshot
    // taken right after insert under-measures the added height and leaves a residual
    // jump once later passes finish growing the extent. Tracking a specific realized
    // paragraph's content-space Y (Offset.Y + its viewport-relative Y, which is invariant
    // under Offset writes — Offset moves the viewport window, not the content) instead
    // lets the same correction re-apply on every subsequent LayoutUpdated tick until the
    // anchor's position stops moving, and composes safely with concurrent touch-drag
    // Offset writes since it only ever adds the anchor's *own* measured movement.
    private BibleParagraph? _pendingUpExtendAnchor;
    private double _pendingUpExtendAnchorContentY;
    private int _pendingUpExtendSettleTicks;
    private const int PendingUpExtendMaxSettleTicks = 30; // safety cap if the anchor container is ever recycled away
    private const double PendingUpExtendSettleEpsilon = 0.5; // px

    private bool IsUpExtendPending => _pendingUpExtendAnchor != null;
    private int _blockedUpExtendCount; // consecutive ExtendWindowUp() calls skipped while pending — diagnostic only

    // Minimum visible sliver (px) for a paragraph to count as "topmost visible" in
    // GetTopVisibleParagraphsOnce — see the comment there for why >0 isn't enough.
    private const double TopVisibleEpsilonPx = 3.0;

    private bool _isApplyingWindowCompensation;   // suppresses ⚡JUMP detector during controlled compensation

    // RebuildParagraphTopCache recomputes each realized paragraph's absolute content-Y by
    // walking the whole visual tree — expensive, and its result (Offset + item-relative-Y)
    // is invariant under pure scrolling, so re-running it on every LayoutUpdated (which fires
    // continuously during scroll and, worse, during the layout churn chapter loading itself
    // causes) is wasted work competing with the same UI thread that Loaded-priority window
    // checks need. Throttled here; forced immediate on the next layout pass whenever window
    // membership actually changes (see _topCacheDirty writes in Extend/Trim/Reinitialize/
    // EnsureChapterInWindow) so newly-realized chapters still get cached promptly.
    private bool _topCacheDirty = true;
    private long _lastTopCacheRebuildTicks;
    private const long TopCacheRebuildThrottleMs = 100;

    // Last (Extent, Viewport, Offset) logged by the ContentHScroll.ScrollChanged
    // diagnostic below — dedupes so it doesn't drown the shared debug log with
    // identical lines on every layout arrange (it used to fire dozens of times
    // per second with unchanged values during unrelated vertical scrolling).
    private (Size Extent, Size Viewport, Vector Offset)? _lastHScrollDiagState;

    // ── H-scroll lock FAB ─────────────────────────────────────────────────
    private Button? _hScrollLockButton;
    private Control? _hScrollLockIconUnlocked;
    private Control? _hScrollLockIconLocked;
    private bool _hScrollLocked;

    // ── Scroll/chapter debug overlay ──────────────────────────────────────
    private Border? _scrollDebugOverlay;
    private TextBlock? _dbgStats;
    private ItemsControl? _dbgEventList;
    private Button? _debugToggleButton;
    private ToggleSwitch? _scrollDebugMenuToggle;
    private readonly ObservableCollection<string> _dbgEvents = new();
    private double _dbgLastVelocity;

    public MainView()
    {
        InitializeComponent();
        _pendingUpExtendAnchor = null;

        _footnoteTextBlock = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        _footnoteFlyout = new Flyout
        {
            Placement = PlacementMode.Bottom,
            Content = new Border { MaxWidth = 420, Padding = new Thickness(8), Child = _footnoteTextBlock }
        };

        Loaded += OnLoaded;

        // Keep _paragraphs in sync when DataContext is set after Loaded fires
        // (e.g. the secondary split pane gets its VM assigned lazily).
        DataContextChanged += (_, _) =>
        {
            if (_subscribedVm != null)
            {
                _subscribedVm.PropertyChanged -= OnVmPropertyChanged;
                _subscribedVm = null;
            }

            if (DataContext is MyBibleApp.ViewModels.ScriptureViewModel vm)
            {
                ApplyReadingText();
                _paragraphs = vm.ParagraphsFor(_activeLayoutEngineVersion);
                _subscribedVm = vm;
                vm.PropertyChanged += OnVmPropertyChanged;

                // Rebuild _windowedItems for the incoming VM. Without this, switching to a tab
                // whose Paragraphs are already loaded leaves the ListBox showing the previous
                // tab's content — Paragraphs won't fire PropertyChanged, so OnVmPropertyChanged
                // never triggers the rebuild. Guard on _paragraphList so initial startup
                // (DataContext set before OnLoaded) is handled by OnLoaded instead.
                if (_paragraphList != null)
                {
                    RebuildChapterGroups();
                    ReinitializeWindow();
                }
            }

            RefreshReaderProgress();
        };

        // Avalonia 12 / ReactiveUI 28 no longer bring System.Reactive's Subscribe(Action<T>), so use
        // PropertyChanged directly. Emit once up front to match GetObservable's replay-current-value.
        void OnIsVisibleChanged(bool isVisible)
        {
            // The secondary split pane starts hidden; wire scroll tracking once it is shown.
            if (isVisible)
                EnsureScrollTrackingAttached();

            RefreshReaderProgress();
        }
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                OnIsVisibleChanged(IsVisible);
        };
        OnIsVisibleChanged(IsVisible);
    }

    // Scrollbar thumb: text loads once it has stopped moving for this long.
    private static readonly TimeSpan ThumbRestDelay = TimeSpan.FromMilliseconds(100);
    private const double ThumbRestSlop = 4;
    private DispatcherTimer? _thumbRestTimer;
    private double _thumbRestY;
    private int _readingLineRequest; // drops a positioning that a later one has overtaken
    private int _reflowRequest;
    private (int Chapter, int Verse)? _reflowTarget; // where the reflow in progress is returning to
    private DispatcherTimer? _topCacheCatchUpTimer;

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _paragraphList  = this.FindControl<ListBox>("ParagraphList");
        // No journal yet: SetJournalLayout(null) is not always called at start-up, so cap the column here too.
        if (_paragraphList != null && PlatformHelper.IsDesktop)
        {
            _paragraphList.MaxWidth = ReaderMaxWidthDip;
            _paragraphList.HorizontalAlignment = HorizontalAlignment.Center;
        }
        if (_paragraphList != null)
        {
            _paragraphList.ItemsSource = _windowedItems;
            _paragraphList.AddHandler(
                Controls.CrossReferenceBlock.ReferenceClickedEvent,
                OnCrossReferenceClicked);
            _paragraphList.AddHandler(
                ScriptureTextBlock.FootnoteClickedEvent,
                (_, e) => ShowFootnote(e.Footnote, e.Anchor));
            // A journal layout may have been set before the list existed.
            ApplyParagraphTemplateForLayout();
            ApplyReadingText();
        }
        _annotationToggle = this.FindControl<ToggleButton>("AnnotationToggle");
        _appMenuButton    = this.FindControl<Button>("AppMenuButton");
        _themeSwatchPanel  = this.FindControl<StackPanel>("ThemeSwatchPanel");
        _readingFontPanel = this.FindControl<WrapPanel>("ReadingFontPanel");
        _textSizeValue = this.FindControl<TextBlock>("TextSizeValue");
        _lineSpacingValue = this.FindControl<TextBlock>("LineSpacingValue");
        _textSmallerButton = this.FindControl<Button>("TextSmallerButton");
        _textLargerButton = this.FindControl<Button>("TextLargerButton");
        _spacingTighterButton = this.FindControl<Button>("SpacingTighterButton");
        _spacingLooserButton = this.FindControl<Button>("SpacingLooserButton");
        _readingSizeResetButton = this.FindControl<Button>("ReadingSizeResetButton");
        _splitViewToggle  = this.FindControl<ToggleButton>("SplitViewToggle");
        _headerLookupButton = this.FindControl<Button>("HeaderLookupButton");
        this.SizeChanged += (_, args) =>
        {
            UpdateLookupPickerMode(args.NewSize.Width);
            UpdateHeaderLayout(args.NewSize.Width);
        };
        UpdateLookupPickerMode(Bounds.Width);
        UpdateHeaderLayout(Bounds.Width);

        // Re-sync the checked translation RadioButton every time the Settings flyout opens —
        // by then its content (including the ItemsControl-generated per-translation radios)
        // is guaranteed to be realized in the visual tree. See UpdateTranslationRadioSelection.
        // The theme and font outlines too: the saved choices load before this view has a tab to hear about them from.
        if (_appMenuButton?.Flyout is Flyout appMenuFlyout)
            appMenuFlyout.Opened += (_, _) =>
            {
                UpdateTranslationRadioSelection();
                UpdateThemeSwatchSelection();
                UpdateReadingFontSelection();
                UpdateReadingSizeControls();
            };

        if (_isSecondaryPane)
        {
            if (_appMenuButton   != null) _appMenuButton.IsVisible   = false;
            if (_splitViewToggle != null) _splitViewToggle.IsVisible = false;
        }
        _inkOverlay     = this.FindControl<InkOverlayCanvas>("InkOverlay");
        _penUnderlay    = this.FindControl<InkOverlayCanvas>("PenUnderlay");
        _inkAreaGrid    = this.FindControl<Grid>("InkAreaGrid");
        _contentHScrollContainer = this.FindControl<ScrollViewer>("ContentHScrollContainer");

        if (!PlatformHelper.IsDesktop && !_uiPrefsLoadStarted)
        {
            _uiPrefsLoadStarted = true;
            _ = LoadUiPrefsAsync();
        }

        if (!PlatformHelper.IsDesktop)
            this.SizeChanged += OnRootSizeChanged;

        // Provide paragraph-position callbacks so ink strokes can anchor to
        // paragraphs and survive virtualizing-panel re-layout.
        if (_inkOverlay != null)
        {
            _inkOverlay.FindParagraphAtContentY = FindParagraphAtContentY;
            _inkOverlay.GetParagraphContentTop = GetParagraphContentTopFast;
            _inkOverlay.StrokeCompleted += (_, e) => StrokeCompleted?.Invoke(this, e);
            _inkOverlay.StrokeRemoved += (_, e) => StrokeRemoved?.Invoke(this, e);
            _inkOverlay.StrokeCompleted += (_, _) => UpdateDesktopJournalInkAreaWidth();
            _inkOverlay.StrokeRemoved += (_, _) => UpdateDesktopJournalInkAreaWidth();
            // Highlights stay on the overlay (above text, Multiply blend).
            _inkOverlay.DrawMode = InkDrawMode.HighlightOnly;
        }

        // Pen underlay sits below the text layer; it mirrors stroke data from the overlay.
        if (_penUnderlay != null && _inkOverlay != null)
        {
            _penUnderlay.DataSource = _inkOverlay;
            _penUnderlay.DrawMode   = InkDrawMode.PenOnly;
            _inkOverlay.RegisterSlave(_penUnderlay);
        }

        _journalsHeaderButton = this.FindControl<Button>("JournalsButton");
        _journalUnsavedBadge = this.FindControl<Border>("JournalUnsavedBadge");
        _activeJournalLabel = this.FindControl<TextBlock>("ActiveJournalLabel");
        _redoButton = this.FindControl<Button>("RedoButton");
        _scrollRail = this.FindControl<ChapterScrollRail>("ReaderScrollRail");
        _scrollMinimap = this.FindControl<ScrollMinimapControl>("ScrollMinimap");
        _scrollMinimap?.SetChapterHeights(_virtualHeights);

        // ── Annotation toolbar controls ──────────────────────────────────────
        _annotationSection  = this.FindControl<Border>("AnnotationSection");
        _penModeButton        = this.FindControl<ToggleButton>("PenModeButton");
        _highlighterModeButton = this.FindControl<ToggleButton>("HighlighterModeButton");
        _eraserModeButton     = this.FindControl<ToggleButton>("EraserModeButton");
        _colorAmber        = this.FindControl<Button>("ColorAmber");
        _colorRed          = this.FindControl<Button>("ColorRed");
        _colorBlue         = this.FindControl<Button>("ColorBlue");
        _colorGreen        = this.FindControl<Button>("ColorGreen");
        _customColorButton = this.FindControl<Button>("CustomColorButton");
        _pointerModeButton = this.FindControl<ToggleButton>("PointerModeButton");
        _undoButton        = this.FindControl<Button>("UndoButton");

        // ── H-scroll lock FAB ─────────────────────────────────────────────
        _hScrollLockButton       = this.FindControl<Button>("HScrollLockButton");
        _hScrollLockIconUnlocked = this.FindControl<Control>("HScrollLockIconUnlocked");
        _hScrollLockIconLocked   = this.FindControl<Control>("HScrollLockIconLocked");

        // ── Debug overlay ────────────────────────────────────────────────
        _scrollDebugOverlay = this.FindControl<Border>("ScrollDebugOverlay");
        _dbgStats           = this.FindControl<TextBlock>("DbgStats");
        _dbgEventList       = this.FindControl<ItemsControl>("DbgEventList");
        _debugToggleButton    = this.FindControl<Button>("DebugToggleButton");
        _scrollDebugMenuToggle = this.FindControl<ToggleSwitch>("ScrollDebugToggle");
        if (_dbgEventList != null)
            _dbgEventList.ItemsSource = _dbgEvents;

        var trimThresholdInput = this.FindControl<NumericUpDown>("TrimThresholdInput");
        if (trimThresholdInput != null)
            trimThresholdInput.Value = (decimal)_trimThresholdMultiplier;

        var idlePreloadTargetInput = this.FindControl<NumericUpDown>("IdlePreloadTargetInput");
        if (idlePreloadTargetInput != null)
            idlePreloadTargetInput.Value = (decimal)_idlePreloadTargetMultiplier;

        // Build the ColorView flyout for the custom-colour button.
        _colorPickerView = new ColorView
        {
            Color          = Color.FromArgb(0xD4, 0xFF, 0xC1, 0x07),
            IsAlphaEnabled = true
        };
        _colorPickerView.ColorChanged += OnColorPickerColorChanged;
        if (_customColorButton != null)
        {
            _customColorButton.Flyout = new Flyout
            {
                Placement = PlacementMode.Top,
                Content   = _colorPickerView
            };
        }

        // Set initial active colour swatch (amber).
        SetActiveColorSwatch(_colorAmber);

        // Build theme swatch and reading font buttons.
        BuildThemeSwatches();
        BuildReadingFontButtons();

        if (DataContext is MyBibleApp.ViewModels.ScriptureViewModel vm)
        {
            _paragraphs = vm.ParagraphsFor(_activeLayoutEngineVersion);
            RebuildChapterGroups();
            ReinitializeWindow();
        }

        if (_paragraphList == null || _annotationToggle == null) return;

        if (_scrollRail != null)
            _scrollRail.SizeChanged += (_, _) => RefreshReaderProgress();

        // ── Scroll offset tracking ───────────────────────────────────────────
        EnsureScrollTrackingAttached();
        RefreshReaderProgress();

        // ── Pen event routing → InkOverlay ──────────────────────────────────
        // Attach to the full content grid (not just the ListBox) so strokes can
        // begin anywhere in the visible area, including the whitespace margins
        // that appear outside the text column when a journal layout sets MaxWidth.
        (_inkAreaGrid ?? (InputElement?)_paragraphList)?.AddHandler(
            PointerPressedEvent, OnListBoxPenPressed, handledEventsToo: true);
        
        // ── Mouse drag scrolling ─────────────────────────────────────────────
        _paragraphList.AddHandler(PointerPressedEvent, OnListBoxMousePressed,
            handledEventsToo: true);
        _paragraphList.AddHandler(PointerMovedEvent, OnListBoxMouseMoved,
            handledEventsToo: true);
        _paragraphList.AddHandler(PointerReleasedEvent, OnListBoxMouseReleased,
            handledEventsToo: true);

        // ── Margin touch panning ────────────────────────────────────────────────
        _leftMarginTouchZone  = this.FindControl<Border>("LeftMarginTouchZone");
        _rightMarginTouchZone = this.FindControl<Border>("RightMarginTouchZone");

        // Tunnel fires on this UserControl BEFORE any child (ListBox, ScrollViewer, etc.)
        // can claim the event. This is the most reliable way to intercept margin touches
        // on Android where child event routing is unpredictable.
        this.AddHandler(PointerPressedEvent, OnMarginTouchPressed,
            routes: RoutingStrategies.Tunnel, handledEventsToo: true);

        // The wheel takes over from a coast, as a press does. Tunnel: the ListBox marks wheel events handled.
        this.AddHandler(PointerWheelChangedEvent, (_, _) => StopFling(),
            routes: RoutingStrategies.Tunnel, handledEventsToo: true);

        if (_inkAreaGrid != null)
        {
            _inkAreaGrid.AddHandler(PointerMovedEvent, OnMarginTouchMoved, handledEventsToo: true);
            _inkAreaGrid.AddHandler(PointerReleasedEvent, OnMarginTouchReleased, handledEventsToo: true);
            _inkAreaGrid.AddHandler(PointerCaptureLostEvent, OnMarginTouchCaptureLost);
            // Forward unhandled wheel events from the margins to the scroll viewer.
            // When the pointer is over the ListBox, its internal ScrollViewer marks
            // the event handled; handledEventsToo:false means we only see margin hits.
            _inkAreaGrid.AddHandler(PointerWheelChangedEvent, OnMarginMouseWheelChanged, handledEventsToo: false);
            // Horizontal wheel (trackpad swipe / Shift+scroll) → pan ContentHScrollContainer.
            // The ListBox only consumes vertical wheel, so Delta.X events propagate; the
            // handledEventsToo:true ensures we catch them even if something else marks handled first.
            _inkAreaGrid.AddHandler(PointerWheelChangedEvent, OnHorizontalWheelChanged, handledEventsToo: true);
            // Keep ink canvas column-offset in sync when the viewport is resized.
            // Also apply the journal HScroll home/remembered position the first time the grid
            // has a valid Extent (setting ScrollViewer.Offset before Extent > 0 is clamped to
            // zero by Avalonia).
            //
            // Two independent triggers feed the same ApplyJournalPan() logic:
            //  - _journalHScrollNeedsReset: journal just activated (always re-evaluate remembered-or-home,
            //    since SetJournalLayout re-runs when Android recreates the process mid-rotation too —
            //    the in-memory flip-detection below is lost across a process restart, this path is not).
            //  - _pendingOrientationRestore: orientation changed while journal was already active and the
            //    process survived the rotation (no re-activation, so the above never fires).
            // Both apply the identical remembered-value-for-current-orientation-or-home logic, so whichever
            // fires first does the correct thing; the other's flag is cleared to avoid a redundant re-apply.
            _inkAreaGrid.SizeChanged += (_, _) =>
            {
                UpdateInkTextColumnOffset();
                HScrollDiagLog($"InkAreaGrid.SizeChanged newSize={_inkAreaGrid.Bounds.Size} " +
                    $"needsReset={_journalHScrollNeedsReset} pendingOrientationRestore={_pendingOrientationRestore} " +
                    $"extent={_contentHScrollContainer?.Extent} viewport={_contentHScrollContainer?.Viewport} " +
                    $"homePanX={_journalHomePanX:F1} hScrollLocked={_hScrollLocked}");
                TryApplyPendingJournalPan();
            };
        }

        if (_contentHScrollContainer != null)
        {
            _contentHScrollContainer.SizeChanged += (_, _) =>
            {
                HScrollDiagLog($"ContentHScroll.SizeChanged newSize={_contentHScrollContainer.Bounds.Size} " +
                    $"viewport={_contentHScrollContainer.Viewport} extent={_contentHScrollContainer.Extent} " +
                    $"inkAreaGrid.Width={_inkAreaGrid?.Width} inkAreaGrid.MinWidth={_inkAreaGrid?.MinWidth}");
                UpdateJournalInkAreaGridWidth();
                UpdateDesktopJournalInkAreaWidth();
                UpdateResponsiveRightMargin();
            };
            UpdateResponsiveRightMargin();
            // Extent can finish catching up to a content resize on a layout pass *after*
            // InkAreaGrid's own SizeChanged stops firing (confirmed via device repro -- see
            // TryApplyPendingJournalPan). ScrollChanged fires on Offset/Extent/Viewport changes,
            // so it catches that case; the _isApplyingJournalPan guard in ApplyJournalPan stops
            // this from re-entering on its own Offset write.
            _contentHScrollContainer.ScrollChanged += (_, _) =>
            {
                var state = (_contentHScrollContainer.Extent, _contentHScrollContainer.Viewport, _contentHScrollContainer.Offset);
                if (state != _lastHScrollDiagState)
                {
                    _lastHScrollDiagState = state;
                    HScrollDiagLog($"ContentHScroll.ScrollChanged extent={state.Item1} " +
                        $"viewport={state.Item2} offset={state.Item3}");
                }
                TryApplyPendingJournalPan();
            };
            // Remove the built-in ScrollGestureRecognizer so all touch panning is
            // handled exclusively by our unified OnMarginTouchMoved handler.
            _contentHScrollContainer.LayoutUpdated += RemoveHScrollContainerRecognizer;
        }

        _annotationToggle.IsCheckedChanged += OnAnnotationToggleChanged;
        UpdateAnnotationState();

        // ── Scroll rail visibility ──
        // Desktop: any scroll or hovering the track reveals it. Mobile: a tap or a fast pan; while hidden it
        // takes no touches at all, so a finger at the screen edge cannot start a drag by accident.
        if (!PlatformHelper.IsDesktop && _scrollRail != null)
        {
            _scrollRail.TrackTakesInput = false;
            _scrollRail.IsHitTestVisible = false;
            _paragraphList.AddHandler(TappedEvent, OnListBoxTapped, handledEventsToo: false);
        }
    }

    private void OnRootSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var isPortrait = OrientationPanHelper.IsPortrait(e.NewSize.Width, e.NewSize.Height);
        var flipped = _lastOrientationIsPortrait.HasValue && _lastOrientationIsPortrait.Value != isPortrait;
        if (flipped)
        {
            _pendingOrientationRestore = true;
            _lastAppliedJournalPanX = null; // fresh settle-cycle: don't compare against a stale prior convergence
        }
        HScrollDiagLog($"OnRootSizeChanged newSize={e.NewSize} isPortrait={isPortrait} " +
            $"prevIsPortrait={_lastOrientationIsPortrait} flipped={flipped} pendingRestore={_pendingOrientationRestore}");
        _lastOrientationIsPortrait = isPortrait;
    }

    // Tracks the last clamped value ApplyJournalPan set, so repeated calls during the
    // InkAreaGrid/ContentHScroll settle-cascade (see ApplyJournalPan) can detect convergence.
    private double? _lastAppliedJournalPanX;

    // Guards against ApplyJournalPan's own Offset write re-entering TryApplyPendingJournalPan via
    // ContentHScrollContainer.ScrollChanged (which fires on Offset changes too, not just
    // Extent/Viewport) -- without this, the nested call would overwrite _lastAppliedJournalPanX
    // before the outer call's convergence check runs, causing a false "converged" every time.
    private bool _isApplyingJournalPan;

    // Applies the remembered pan for the current orientation if one has ever been captured,
    // otherwise falls back to the journal's fixed home-pan position. Callers must have already
    // verified _contentHScrollContainer.Extent.Width > Viewport.Width (h-scroll actually applies).
    //
    // Returns whether the result has converged and callers can stop re-invoking this: either the
    // value fit without clamping (Extent is definitely big enough), or the clamped value matches
    // the previous call's (Extent has stopped changing, even if the target is legitimately out of
    // range). Extent grows through several intermediate sizes after an orientation change or
    // journal activation (InkAreaGrid.Width is set to viewportWidth+LeftBufferDip only after
    // ContentHScrollContainer's own SizeChanged/UpdateJournalInkAreaGridWidth runs, which can be
    // one or more layout passes behind the InkAreaGrid.SizeChanged firing that invokes this) --
    // applying once against a not-yet-final Extent silently under-restores (confirmed via device
    // repro: a P->L rotation clamped a 421.7 remembered value down to 330.8 against a transient
    // Extent of 1716.2, before Extent grew to its true 2235.8 a moment later).
    private bool ApplyJournalPan()
    {
        if (_contentHScrollContainer == null) return true;
        var remembered = _lastOrientationIsPortrait == true ? _portraitPanX
            : _lastOrientationIsPortrait == false ? _landscapePanX
            : null;
        var target = remembered ?? _journalHomePanX;
        var clamped = OrientationPanHelper.ClampPanX(target,
            _contentHScrollContainer.Extent.Width, _contentHScrollContainer.Viewport.Width);
        _isApplyingJournalPan = true;
        try
        {
            _contentHScrollContainer.Offset = new Vector(clamped, 0);
        }
        finally
        {
            _isApplyingJournalPan = false;
        }
        var converged = clamped == target || clamped == _lastAppliedJournalPanX;
        _lastAppliedJournalPanX = clamped;
        HScrollDiagLog($"ApplyJournalPan isPortrait={_lastOrientationIsPortrait} remembered={remembered} " +
            $"converged={converged} " +
            $"homePanX={_journalHomePanX:F1} target={target:F1} clamped={clamped:F1}");
        return converged;
    }

    // Shared retry entry point for both InkAreaGrid.SizeChanged (fires while InkAreaGrid's own
    // Bounds are changing) and ContentHScrollContainer.ScrollChanged (fires whenever Extent,
    // Viewport, or Offset change -- which can happen on a layout pass *after* InkAreaGrid's own
    // Bounds stop changing, confirmed via device repro: InkAreaGrid finished growing to its final
    // width in the same SizeChanged firing where the restore was applied and found not-converged,
    // and no further InkAreaGrid.SizeChanged ever fired even though Extent caught up moments
    // later -- there was nothing subscribed to notice that).
    private void TryApplyPendingJournalPan()
    {
        if (_isApplyingJournalPan || _contentHScrollContainer == null) return;

        if (_journalHScrollNeedsReset
            && _contentHScrollContainer.Extent.Width > _contentHScrollContainer.Viewport.Width)
        {
            if (ApplyJournalPan())
            {
                _journalHScrollNeedsReset = false;
                _pendingOrientationRestore = false;
                HScrollDiagLog("Journal-activation pan applied and converged, needsReset cleared.");
            }
            else
            {
                HScrollDiagLog("Journal-activation pan applied but not yet converged -- Extent still settling, needsReset stays pending.");
            }
        }
        else if (_pendingOrientationRestore
            && _journalHomePanX > 0
            && _contentHScrollContainer.Extent.Width > _contentHScrollContainer.Viewport.Width)
        {
            if (ApplyJournalPan())
            {
                _pendingOrientationRestore = false;
                HScrollDiagLog("Orientation-change pan re-applied and converged.");
            }
            else
            {
                HScrollDiagLog("Orientation-change pan re-applied but not yet converged -- Extent still settling, stays pending.");
            }
        }
    }

    private void CaptureAndPersistPan(double newX)
    {
        // _lastOrientationIsPortrait is only non-null on mobile (Task 4 only hooks
        // OnRootSizeChanged when !PlatformHelper.IsDesktop), so this is a no-op on desktop.
        HScrollDiagLog($"CaptureAndPersistPan newX={newX:F1} isPortrait={_lastOrientationIsPortrait} " +
            $"portraitPanX(before)={_portraitPanX} landscapePanX(before)={_landscapePanX}");
        if (_lastOrientationIsPortrait == true) _portraitPanX = newX;
        else if (_lastOrientationIsPortrait == false) _landscapePanX = newX;
        else return;

        _ = _uiPrefsStore.SaveJournalPanAsync(_portraitPanX, _landscapePanX);
    }

    private void RemoveHScrollContainerRecognizer(object? sender, EventArgs e)
    {
        if (_contentHScrollContainer == null) return;
        var scp = _contentHScrollContainer.GetVisualDescendants()
            .OfType<ScrollContentPresenter>().FirstOrDefault();
        if (scp == null) return;
        foreach (var r in scp.GestureRecognizers.OfType<ScrollGestureRecognizer>().ToList())
            scp.GestureRecognizers.Remove(r);
        _contentHScrollContainer.LayoutUpdated -= RemoveHScrollContainerRecognizer;
    }

    private void EnsureScrollTrackingAttached()
    {
        if (_isScrollTrackingAttached || _paragraphList == null)
            return;

        var sv = _paragraphList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (sv == null)
        {
            // For hidden/unrealized panes, wait for layout updates instead of posting
            // recursive UI-thread callbacks that can starve startup.
            if (!_waitingForLayoutToAttachScrollViewer)
            {
                _paragraphList.LayoutUpdated += OnParagraphListLayoutUpdated;
                _waitingForLayoutToAttachScrollViewer = true;
            }
            return;
        }

        if (_waitingForLayoutToAttachScrollViewer)
        {
            _paragraphList.LayoutUpdated -= OnParagraphListLayoutUpdated;
            _waitingForLayoutToAttachScrollViewer = false;
        }

        _paragraphScrollViewer = sv;
        _paragraphScrollViewer.ScrollChanged += OnParagraphScrollChanged;
        _isScrollTrackingAttached = true;

        _virtualScrollPanel ??= _paragraphList.GetVisualDescendants()
            .OfType<VirtualScrollPanel>().FirstOrDefault();
        UpdateSpacers();   // apply any pre-computed heights if InitializeVirtualHeights ran first

        var scp = sv.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault();
        if (scp != null)
        {
            foreach (var r in scp.GestureRecognizers.OfType<ScrollGestureRecognizer>().ToList())
                scp.GestureRecognizers.Remove(r);
        }

        // Keep the paragraph-position cache fresh for as long as the view lives.
        // The cache (_chapterStartY / _chapterLocalTops) must be rebuilt after
        // every layout change caused by windowed chapter loads/unloads — if it is
        // stale, the ink drift-correction delta is wrong and strokes render at an
        // offset of ±removed-chapter-height from the correct position.
        // EnsureScrollTrackingAttached() returns immediately on re-entry
        // (because _isScrollTrackingAttached is now true), so subscribing here is
        // cheap and idempotent across repeated calls.
        _paragraphList.LayoutUpdated += OnParagraphListLayoutUpdated;
    }

    private long _lastLayoutUpdatedTicks;

    private void OnParagraphListLayoutUpdated(object? sender, EventArgs e)
    {
        var nowMs = Environment.TickCount64;
        if (_lastLayoutUpdatedTicks != 0)
        {
            var gapMs = nowMs - _lastLayoutUpdatedTicks;
            // LayoutUpdated fires once per real layout pass. A 60Hz-ish UI thread should see
            // this every ~16ms while anything is animating/scrolling; a much larger gap means
            // some layout pass itself took that long (e.g. a chapter-load's measure/arrange
            // work), which is exactly the kind of stall that could stretch inertia's fixed
            // tick-count decay over many extra real seconds. Only log when it's notably slow —
            // this fires far too often to log unconditionally.
            if (gapMs > 32 && EnableScrollDebugLogging)
                Console.WriteLine($"[{ScrollLogTag}] LayoutUpdated gap={gapMs}ms (slow layout pass)");
        }
        _lastLayoutUpdatedTicks = nowMs;

        EnsureScrollTrackingAttached();
        ApplyPendingTopCompensation();

        var now = Environment.TickCount64;
        if (!_topCacheDirty && now - _lastTopCacheRebuildTicks < TopCacheRebuildThrottleMs)
        {
            ScheduleTopCacheCatchUp();
            return;
        }

        _topCacheDirty = false;
        _lastTopCacheRebuildTicks = now;
        var sw = Stopwatch.StartNew();
        RebuildParagraphTopCache();
        if (sw.ElapsedMilliseconds > 5 && EnableScrollDebugLogging)
            Console.WriteLine($"[{ScrollLogTag}] RebuildParagraphTopCache took {sw.ElapsedMilliseconds}ms");
    }

    // A skipped rebuild must still happen. A pass that applies a scroll correction is measured against the old
    // arrangement, and if it is the last one the throttle lets through, ink stays off by the whole correction.
    private void ScheduleTopCacheCatchUp()
    {
        if (_topCacheCatchUpTimer == null)
        {
            _topCacheCatchUpTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TopCacheRebuildThrottleMs) };
            _topCacheCatchUpTimer.Tick += (_, _) =>
            {
                _topCacheCatchUpTimer!.Stop();
                _lastTopCacheRebuildTicks = Environment.TickCount64;
                RebuildParagraphTopCache();
                _inkOverlay?.Refresh();
            };
        }

        if (!_topCacheCatchUpTimer.IsEnabled)
            _topCacheCatchUpTimer.Start();
    }

    private void ApplyPendingTopCompensation()
    {
        var sv = _paragraphScrollViewer;
        if (sv == null || !IsUpExtendPending) return;

        var anchor = _pendingUpExtendAnchor!;
        var anchorItem = _paragraphList?.GetVisualDescendants()
            .OfType<ListBoxItem>()
            .FirstOrDefault(x => ReferenceEquals(x.DataContext, anchor));
        var anchorViewportY = anchorItem?.TranslatePoint(default, sv)?.Y;

        if (anchorViewportY == null)
        {
            // Anchor container isn't realized this pass (rare — window is only a few
            // chapters, containers should normally survive an up-extend). Give layout
            // a few more ticks before giving up so we don't miss a late realization.
            if (++_pendingUpExtendSettleTicks >= PendingUpExtendMaxSettleTicks)
            {
                DbgLog("  ↳ up-compensate    anchor lost, giving up");
                ClearPendingUpExtend();
            }
            return;
        }

        var newContentY = sv.Offset.Y + anchorViewportY.Value;
        var delta = newContentY - _pendingUpExtendAnchorContentY;

        if (Math.Abs(delta) > PendingUpExtendSettleEpsilon)
        {
            var newOff = sv.Offset.Y + delta;
            DbgLog($"  ↳ up-compensate    Δ=+{delta:F1}px  off:{sv.Offset.Y:F0}→{newOff:F0}  (anchor Δ)");
            _isApplyingWindowCompensation = true;
            _lastScrollOffset += delta; // keeping the text still is not scrolling: don't reveal the rail for it
            sv.Offset = new Vector(sv.Offset.X, newOff);
            _isApplyingWindowCompensation = false;

            _pendingUpExtendAnchorContentY = newContentY;
            if (++_pendingUpExtendSettleTicks >= PendingUpExtendMaxSettleTicks)
                ClearPendingUpExtend();
        }
        else
        {
            // Anchor stopped moving — layout has settled.
            ClearPendingUpExtend();
        }
    }

    private void ClearPendingUpExtend()
    {
        _pendingUpExtendAnchor = null;
        _pendingUpExtendAnchorContentY = 0;
        _pendingUpExtendSettleTicks = 0;
    }

    private void OnParagraphScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_paragraphScrollViewer == null)
            return;

        // During tab switch, suppress all scroll-driven side effects until restore completes.
        if (_suppressScrollEventsForTabSwitch)
            return;

        if (ScrollTrace.Enabled)
        {
            var traceOffset = _paragraphScrollViewer.Offset.Y;
            var traceDelta = traceOffset - _lastScrollOffset;
            // A step against the coast that our own window compensation did not make is the bug being hunted.
            var reversed = _fling != null && !_isApplyingWindowCompensation && _traceFlingSign != 0 &&
                           Math.Sign(traceDelta) == -Math.Sign(_traceFlingSign);
            Trace($"scrl  y={traceOffset:F1} d={traceDelta:+0.0;-0.0;0.0} fling={(_fling != null ? "Y" : "n")} " +
                  $"pan={(_isTouchPanning ? "Y" : "n")} owner={_panPointerId?.ToString() ?? "-"} comp={(_isApplyingWindowCompensation ? "Y" : "n")} " +
                  $"upPending={(IsUpExtendPending ? "Y" : "n")} win={_windowStart + 1}..{_windowEnd} extent={_paragraphScrollViewer.Extent.Height:F0}" +
                  (reversed ? "  <<< AGAINST FLING" : ""));
        }

        _inkOverlay?.UpdateScrollOffset(_paragraphScrollViewer.Offset.Y);
        UpdateReaderProgress(_paragraphScrollViewer);
        if (_scrollMinimap != null && _chapterGroups.Count > 0)
        {
            // Reuse GetVisibleChapterRange rather than handing the minimap raw scroll pixels:
            // it already resolves the case where the viewport sits out in a virtual spacer
            // beyond the loaded window, and it answers in chapter numbers — the coordinate the
            // minimap's chapter strip is actually drawn in.
            var vpTop = _paragraphScrollViewer.Offset.Y;
            var (visTop, visBottom) = GetVisibleChapterRange(
                vpTop, vpTop + _paragraphScrollViewer.Viewport.Height);
            // Window range goes with the viewport so it is always current — see SetChapterHeights.
            _scrollMinimap.SetViewport(visTop, visBottom, _windowStart, _windowEnd);
        }

        // Don't interfere while the user is dragging the scrollbar thumb.
        if (_isDraggingProgressBar) return;

        // Track scroll velocity to reveal scrollbar and chapter markers only during fast panning.
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastScrollTime).TotalSeconds;
        var currentOffset = _paragraphScrollViewer.Offset.Y;

        // Desktop shows the rail for any scroll; anywhere, scrolling keeps an already visible rail up.
        if (currentOffset != _lastScrollOffset && (PlatformHelper.IsDesktop || _scrollRail?.IsRevealed == true))
            ShowScrollRail();

        if (elapsed > 0 && elapsed < 1)
        {
            var velocity = Math.Abs(currentOffset - _lastScrollOffset) / elapsed;
            _dbgLastVelocity = velocity;

            if (velocity >= ScrollVelocityThreshold)
            {
                _fastScrollCount++;
                // On mobile, reveal the rail only during fast panning — not slow drags.
                ShowScrollRail(withMarks: _fastScrollCount >= FastScrollCountThreshold);
            }
            else
            {
                _fastScrollCount = 0;
            }
        }

        // Debug: flag large unexpected jumps (distinguish from normal momentum).
        if (_scrollDebugOverlay?.IsVisible == true)
        {
            var delta = currentOffset - _lastScrollOffset;
            if (Math.Abs(delta) > 150 && elapsed is > 0 and < 0.5 && !_isApplyingWindowCompensation)
                DbgLog($"⚡JUMP  {_lastScrollOffset:F0}→{currentOffset:F0}  Δ={delta:+0;-0}px");
            DbgUpdateStats();
        }

        // Every ScrollChanged, unconditionally — console-only (bypasses DbgLog's bounded
        // in-app collections, which would overflow fast at this frequency). Deliberately
        // redundant with the inertia-tick log during a coast: if Offset writes from
        // OnFlingFrame don't show up here in lockstep, that itself is a finding (would mean
        // something other than our inertia is driving the scroll, or ScrollChanged is being
        // suppressed/delayed relative to the Offset write that caused it).
        if (EnableScrollDebugLogging)
            Console.WriteLine($"[{ScrollLogTag}] ScrollChanged offsetY={currentOffset:F0} Δ={currentOffset - _lastScrollOffset:+0;-0}px " +
                $"elapsedMs={elapsed * 1000:F0} extent={_paragraphScrollViewer.Extent.Height:F0} viewport={_paragraphScrollViewer.Viewport.Height:F0} " +
                $"compensating={_isApplyingWindowCompensation}");

        _lastScrollOffset = currentOffset;
        _lastScrollTime = now;

        // Reset the "scroll stopped" timer — the next fast pan has to build up again.
        var scrollStopVersion = ++_scrollStopVersion;
        _ = Task.Delay(800).ContinueWith(t =>
        {
            if (_scrollStopVersion != scrollStopVersion) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_scrollStopVersion != scrollStopVersion) return;
                _fastScrollCount = 0;
            });
        }, TaskScheduler.Default);

        // Immediate (no debounce): ensure the chapters immediately adjacent to
        // the visible range are loaded. Fires at Loaded priority on the very next
        // frame — fast enough to stay ahead of momentum scrolling.
        if (!_immediateExtendPending && !_isAdjustingWindow)
        {
            _immediateExtendPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                _immediateExtendPending = false;
                CheckWindowExtend();
            }, DispatcherPriority.Loaded);
        }

        // Debounced (100 ms after scroll stops): trim chapters that are no longer
        // near the viewport. Collapsing rapid events prevents thrashing.
        if (!_isAdjustingWindow)
            ScheduleWindowBoundsCheck();
    }

    /// <summary>
    /// Debounced (100ms) call to CheckWindowBounds. Called on every scroll event, and also
    /// explicitly on mouse-drag/touch-pan release, since a release with no further movement
    /// produces no ScrollChanged event to re-arm the debounce — without this, ending a drag
    /// that way would leave a deferred trim pending forever instead of catching up once idle.
    /// </summary>
    private void ScheduleWindowBoundsCheck()
    {
        var windowCheckVersion = ++_windowCheckVersion;
        _ = Task.Delay(100).ContinueWith(t =>
        {
            if (_windowCheckVersion != windowCheckVersion) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_windowCheckVersion == windowCheckVersion)
                    CheckWindowBounds();
            }, DispatcherPriority.Loaded);
        }, TaskScheduler.Default);
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScriptureViewModel.Paragraphs) && sender is ScriptureViewModel vm)
        {
            _paragraphs = vm.ParagraphsFor(_activeLayoutEngineVersion);
            RebuildChapterGroups();
            ReinitializeWindow();
        }
        // Don't call RefreshReaderProgress() here — the ListBox is mid-render when
        // Paragraphs changes; reading the visual tree now gives stale positions.
        // OnParagraphScrollChanged fires naturally once the list settles.
    }

    private void RefreshReaderProgress()
    {
        EnsureScrollTrackingAttached();
        if (_paragraphScrollViewer != null)
            UpdateReaderProgress(_paragraphScrollViewer);
    }

    // ── Pen press routing ────────────────────────────────────────────────────

    private void OnPointerModeIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_inkOverlay == null) return;
        _inkOverlay.AllowMouseInput = _pointerModeButton?.IsChecked == true;
    }

    private void OnListBoxPenPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_annotationToggle?.IsChecked != true) return;
        if (e.Pointer.Type != PointerType.Pen && !(_inkOverlay?.AllowMouseInput == true && e.Pointer.Type == PointerType.Mouse)) return;
        if (_inkOverlay == null) return;

        // Start a stroke at the pen's viewport position relative to the overlay.
        var pos = e.GetPosition(_inkOverlay);
        _inkOverlay.StartStroke(pos);

        // Capture the pointer to the overlay.
        // All subsequent PointerMoved / PointerReleased events now go directly
        // to InkOverlay.OnPointerMoved / OnPointerReleased, bypassing the ListBox.
        e.Pointer.Capture(_inkOverlay);
        e.Handled = true;

    }

    // ── Annotation toggle / scroll gesture swap ───────────────────────────────

    private void OnAnnotationToggleChanged(object? sender, RoutedEventArgs e)
    {
        UpdateAnnotationState();
    }

    // ── Bible Reading overlay ─────────────────────────────────────────────────

    private void OnBibleReadingButtonClick(object? sender, RoutedEventArgs e) =>
        BibleReadingRequested?.Invoke(this, EventArgs.Empty);

    private void OnJournalsButtonClick(object? sender, RoutedEventArgs e) =>
        JournalsRequested?.Invoke(this, EventArgs.Empty);

    // ── H-scroll lock FAB ────────────────────────────────────────────────────

    private void OnHScrollLockButtonClick(object? sender, RoutedEventArgs e)
    {
        _hScrollLocked = !_hScrollLocked;
        UpdateHScrollLockButton();
    }

    private void UpdateHScrollLockButton()
    {
        if (_hScrollLockIconUnlocked != null) _hScrollLockIconUnlocked.IsVisible = !_hScrollLocked;
        if (_hScrollLockIconLocked   != null) _hScrollLockIconLocked.IsVisible   = _hScrollLocked;
        if (_hScrollLockButton       != null) _hScrollLockButton.Background =
            _hScrollLocked ? new SolidColorBrush(Color.FromRgb(0xFF, 0x80, 0x00)) : null;
    }

    // ── Split-view toggle ────────────────────────────────────────────────────

    private void OnSplitViewToggleIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressSplitEvent) return;
        SplitToggled?.Invoke(this, _splitViewToggle?.IsChecked == true);
    }

    /// <summary>Captures the current ink strokes so they can be stored per-tab.</summary>
    public Controls.InkOverlayCanvas.InkState? CaptureInkState() => _inkOverlay?.CaptureState();

    /// <summary>Restores a previously captured ink state when switching back to a tab.</summary>
    public void RestoreInkState(Controls.InkOverlayCanvas.InkState? state) => _inkOverlay?.RestoreState(state);

    /// <summary>Captures the current scroll offset so it can be stored per-tab.</summary>
    public double? CaptureScrollOffset()
    {
        var offset = _paragraphScrollViewer?.Offset.Y;
        if (DataContext is ScriptureViewModel vm)
            vm.AppVM.AppendSyncDebugLog($"[Scroll] CaptureScrollOffset → Y={offset?.ToString("F1") ?? "null"}");
        return offset;
    }

    /// <summary>Forces the ink overlay scroll offset to match the current scroll viewer position.
    /// Call after loading journal strokes so the ink canvas renders at the right content-Y.</summary>
    public void SyncInkScrollOffset()
    {
        if (_inkOverlay == null || _paragraphScrollViewer == null) return;
        _inkOverlay.UpdateScrollOffset(_paragraphScrollViewer.Offset.Y);
        if (DataContext is ScriptureViewModel vm)
            vm.AppVM.AppendSyncDebugLog($"[Ink] SyncInkScrollOffset → Y={_paragraphScrollViewer.Offset.Y:F1}");
    }

    /// <summary>Suppresses scroll-driven side effects (header sync, chapter markers, reading progress).
    /// Call before changing DataContext during tab switches to prevent stale scroll events.</summary>
    public void SuppressScrollEvents()
    {
        _suppressScrollEventsForTabSwitch = true;
        _suppressReaderProgressSync = true;
    }

    /// <summary>Navigates to a verse and then clears scroll suppression flags.
    /// Used during tab switches when there is no saved scroll offset.</summary>
    public async Task NavigateToVerseAndUnsuppressAsync(int chapter, int verse)
    {
        try
        {
            await ScrollToReferenceAsync(chapter, verse);
        }
        finally
        {
            // Clear suppression after one more layout pass so the offset is stable.
            Dispatcher.UIThread.Post(() =>
            {
                _suppressScrollEventsForTabSwitch = false;
                _suppressReaderProgressSync = false;
                // Sync the ink overlay to the current scroll position.
                if (_paragraphScrollViewer != null)
                    _inkOverlay?.UpdateScrollOffset(_paragraphScrollViewer.Offset.Y);
                RefreshReaderProgress();
                _lastScrollOffset = _paragraphScrollViewer?.Offset.Y ?? 0; // the restore was not the user scrolling
                LoadNeighbours(); // the jump built only the target, and no scroll event is coming to ask for more
                if (DataContext is ScriptureViewModel vm)
                    vm.AppVM.AppendSyncDebugLog("[Scroll] Suppress flags cleared");
            }, DispatcherPriority.Loaded);
        }
    }

    private void OnScrollRestoreLayoutUpdated(object? sender, EventArgs e)
    {
        if (_pendingScrollRestoreY == null || _paragraphScrollViewer == null)
        {
            FinishScrollRestore();
            return;
        }

        var target = _pendingScrollRestoreY.Value;
        var current = _paragraphScrollViewer.Offset.Y;
        _scrollRestoreRetries++;

        // If the offset is already where we want it, count as stable.
        if (Math.Abs(current - target) < 1.0)
        {
            if (DataContext is ScriptureViewModel vm)
                vm.AppVM.AppendSyncDebugLog($"[Scroll] RestoreScrollOffset stable at Y={current:F1} (after {_scrollRestoreRetries} passes)");
            FinishScrollRestore();
            return;
        }

        // Safety: don't loop forever.
        if (_scrollRestoreRetries > 20)
        {
            if (DataContext is ScriptureViewModel vm)
                vm.AppVM.AppendSyncDebugLog($"[Scroll] RestoreScrollOffset gave up after {_scrollRestoreRetries} passes (current={current:F1}, target={target:F1})");
            FinishScrollRestore();
            return;
        }

        // Re-apply the offset on each layout pass until it sticks.
        _paragraphScrollViewer.Offset = new Vector(_paragraphScrollViewer.Offset.X, target);
    }

    private void FinishScrollRestore()
    {
        _pendingScrollRestoreY = null;
        ClearScrollRestoreHook();

        // Clear suppression after one more layout pass so the offset is stable.
        Dispatcher.UIThread.Post(() =>
        {
            _suppressScrollEventsForTabSwitch = false;
            _suppressReaderProgressSync = false;
            // Sync the ink overlay to the current scroll position (it was not updated
            // while suppression was active, which causes drift over multiple tab switches).
            if (_paragraphScrollViewer != null)
                _inkOverlay?.UpdateScrollOffset(_paragraphScrollViewer.Offset.Y);
            RefreshReaderProgress();
            if (DataContext is ScriptureViewModel vm)
                vm.AppVM.AppendSyncDebugLog("[Scroll] Suppress flags cleared");
        }, DispatcherPriority.Loaded);
    }

    private void ClearScrollRestoreHook()
    {
        if (_paragraphList != null)
            _paragraphList.LayoutUpdated -= OnScrollRestoreLayoutUpdated;
    }

    /// <summary>Called by AppShellView to hide controls that are redundant in the secondary pane.</summary>
    public void MarkAsSecondaryPane()
    {
        _isSecondaryPane = true;
        // Controls assigned in OnLoaded; apply now if already loaded, else OnLoaded handles it.
        if (_appMenuButton   != null) _appMenuButton.IsVisible   = false;
        if (_splitViewToggle != null) _splitViewToggle.IsVisible = false;
    }

    /// <summary>Called by AppShellView to sync the button state without re-firing the event.</summary>
    public void SetSplitActive(bool isActive)
    {
        _suppressSplitEvent = true;
        if (_splitViewToggle != null) _splitViewToggle.IsChecked = isActive;
        _suppressSplitEvent = false;
    }

    private void UpdateAnnotationState()
    {
        if (_paragraphList == null) return;
        bool isAnnotating = _annotationToggle?.IsChecked == true;
        if (_annotationSection != null)
            _annotationSection.IsVisible = isAnnotating;
    }

    // ── Toolbar: pen / eraser mode ────────────────────────────────────────────

    private void OnPenModeIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressToolbarUpdates) return;

        if (_penModeButton?.IsChecked == true)
        {
            _suppressToolbarUpdates = true;
            if (_highlighterModeButton != null) _highlighterModeButton.IsChecked = false;
            if (_eraserModeButton != null) _eraserModeButton.IsChecked = false;
            _suppressToolbarUpdates = false;
            if (_inkOverlay != null) { _inkOverlay.IsEraserMode = false; _inkOverlay.IsHighlighterMode = false; }
        }
        else
        {
            // Prevent un-checking pen unless another mode is taking over.
            if (_highlighterModeButton?.IsChecked != true && _eraserModeButton?.IsChecked != true)
            {
                _suppressToolbarUpdates = true;
                if (_penModeButton != null) _penModeButton.IsChecked = true;
                _suppressToolbarUpdates = false;
            }
        }
    }

    private void OnHighlighterModeIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressToolbarUpdates) return;

        if (_highlighterModeButton?.IsChecked == true)
        {
            _suppressToolbarUpdates = true;
            if (_penModeButton    != null) _penModeButton.IsChecked    = false;
            if (_eraserModeButton != null) _eraserModeButton.IsChecked = false;
            _suppressToolbarUpdates = false;
            if (_inkOverlay != null) { _inkOverlay.IsEraserMode = false; _inkOverlay.IsHighlighterMode = true; }
        }
        else
        {
            // Prevent un-checking highlighter unless another mode is taking over.
            if (_penModeButton?.IsChecked != true && _eraserModeButton?.IsChecked != true)
            {
                _suppressToolbarUpdates = true;
                if (_highlighterModeButton != null) _highlighterModeButton.IsChecked = true;
                _suppressToolbarUpdates = false;
            }
        }
    }

    private void OnEraserModeIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressToolbarUpdates) return;

        if (_eraserModeButton?.IsChecked == true)
        {
            _suppressToolbarUpdates = true;
            if (_penModeButton        != null) _penModeButton.IsChecked        = false;
            if (_highlighterModeButton != null) _highlighterModeButton.IsChecked = false;
            _suppressToolbarUpdates = false;
            if (_inkOverlay != null) { _inkOverlay.IsEraserMode = true; _inkOverlay.IsHighlighterMode = false; }
        }
        else
        {
            // Prevent un-checking eraser unless another mode is taking over.
            if (_penModeButton?.IsChecked != true && _highlighterModeButton?.IsChecked != true)
            {
                _suppressToolbarUpdates = true;
                if (_eraserModeButton != null) _eraserModeButton.IsChecked = true;
                _suppressToolbarUpdates = false;
            }
        }
    }

    // ── Toolbar: undo ─────────────────────────────────────────────────────────

    private void OnUndoButtonClick(object? sender, RoutedEventArgs e)
    {
        _inkOverlay?.UndoStroke();
    }

    private void OnRedoButtonClick(object? sender, RoutedEventArgs e)
    {
        _inkOverlay?.RedoStroke();
    }

    // ── Toolbar: colour selection ─────────────────────────────────────────────

    private void OnColorSwatchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        if (button.Tag is not string colorHex) return;
        var color = Color.Parse(colorHex);

        ApplyColor(color);
        SetActiveColorSwatch(button);

        // Reset the custom-colour button back to its default appearance.
        if (_customColorButton != null)
            _customColorButton.ClearValue(Button.BackgroundProperty);

        // Sync ColorView so it reflects the chosen preset.
        if (_colorPickerView != null) _colorPickerView.Color = color;

        // Switch out of eraser mode when a colour is chosen; preserve pen/highlighter mode.
        if (_eraserModeButton?.IsChecked == true)
        {
            _suppressToolbarUpdates = true;
            if (_penModeButton    != null) _penModeButton.IsChecked    = true;
            if (_eraserModeButton != null) _eraserModeButton.IsChecked = false;
            if (_highlighterModeButton != null) _highlighterModeButton.IsChecked = false;
            _suppressToolbarUpdates = false;
            if (_inkOverlay != null) { _inkOverlay.IsEraserMode = false; _inkOverlay.IsHighlighterMode = false; }
        }
    }

    private void OnColorPickerColorChanged(object? sender, ColorChangedEventArgs e)
    {
        ApplyColor(e.NewColor);

        // Tint the custom-colour button to show the chosen colour.
        if (_customColorButton != null)
            _customColorButton.Background = new SolidColorBrush(e.NewColor);

        // Deselect preset swatches – a custom colour is now active.
        SetActiveColorSwatch(null);

        // Switch out of eraser mode when a colour is chosen; preserve pen/highlighter mode.
        if (_eraserModeButton?.IsChecked == true)
        {
            _suppressToolbarUpdates = true;
            if (_penModeButton    != null) _penModeButton.IsChecked    = true;
            if (_eraserModeButton != null) _eraserModeButton.IsChecked = false;
            if (_highlighterModeButton != null) _highlighterModeButton.IsChecked = false;
            _suppressToolbarUpdates = false;
            if (_inkOverlay != null) { _inkOverlay.IsEraserMode = false; _inkOverlay.IsHighlighterMode = false; }
        }
    }

    private void ApplyColor(Color color)
    {
        if (_inkOverlay != null) _inkOverlay.PenColor = color;
    }

    private void SetActiveColorSwatch(Button? button)
    {
        _activeColorSwatch?.Classes.Remove("selected");
        _activeColorSwatch = button;
        _activeColorSwatch?.Classes.Add("selected");
    }

    private void UpdateReaderProgress(ScrollViewer scrollViewer)
    {
        if (_paragraphList == null || _paragraphs.Count == 0)
            return;

        // Single visual-tree walk shared by both the progress thumb and verse sync.
        // Not throttled: the thumb is a continuously-visible, per-frame-tracked element —
        // caching this across a time window (as tried previously) freezes its position for
        // the whole window and makes it visibly step instead of track smoothly, which reads
        // as worse jank than the walk's own cost. FindParagraphIndex below is now O(1)
        // (was the actual dominant per-tick cost, scaling with total paragraph count rather
        // than the small number of realized/visible items this walk scans), so there's no
        // longer a strong reason to throttle this at all.
        var (topParagraph, topOffset, topBodyText) = GetTopVisibleParagraphsOnce();

        var plain = IsInfiniteScrollDisabled;
        if (_scrollRail != null)
        {
            _scrollRail.IsPlain = plain;
            if (plain)
                _scrollRail.ViewportShare = scrollViewer.Extent.Height > 0
                    ? scrollViewer.Viewport.Height / scrollViewer.Extent.Height
                    : 1;

            if (!_isDraggingProgressBar && !_suppressScrollEventsForTabSwitch &&
                (plain ? ScrolledFraction(scrollViewer) : ReadingLineFraction(scrollViewer)) is { } fraction)
            {
                _scrollRail.ThumbFraction = fraction;
            }
        }

        // While the chapter thumb is held the header names where it points (ShowDragReference), not what is on screen.
        // The plain thumb scrolls the text as it goes, so there the screen is the truth.
        if (_suppressReaderProgressSync || (_isDraggingProgressBar && !plain)) return;

        if (topParagraph == null) return;

        if (DataContext is ScriptureViewModel vm)
        {
            var syncParagraph = topBodyText ?? topParagraph;
            vm.Header = $"{vm.BookTitle} {syncParagraph.StartChapter}:{syncParagraph.StartVerse}";
            vm.UpdateLookupFromReaderProgress(syncParagraph.StartChapter, syncParagraph.StartVerse);
        }
    }

    // ── Custom index-based scrollbar ─────────────────────────────────────────
    //
    // Positions are fractions of the book in paragraph-index units (only a few chapters are ever laid out). The thumb
    // reads a "reading line" whose height on screen equals its height on the track: top of the screen at the start of
    // the book, bottom of the screen at the end. So the thumb reaches both ends, and it crosses a chapter's rail line
    // exactly when the number it shows changes.

    private static double ScrolledFraction(ScrollViewer scrollViewer)
    {
        var scrollable = scrollViewer.Extent.Height - scrollViewer.Viewport.Height;
        return scrollable > 0 ? Math.Clamp(scrollViewer.Offset.Y / scrollable, 0, 1) : 0;
    }

    private double? ReadingLineFraction(ScrollViewer scrollViewer)
    {
        if (_paragraphList == null || _paragraphs.Count == 0 || _windowStart >= _chapterFirstIndex.Length)
            return null;

        var scrollable = scrollViewer.Extent.Height - scrollViewer.Viewport.Height;
        var atWindowTop = scrollViewer.Offset.Y <= 0;
        var atWindowBottom = scrollable > 0 && scrollViewer.Offset.Y >= scrollable - 1;
        // With one chapter loaded at a time the scroll viewer's ends are not the book's ends.
        if (atWindowTop && _windowStart == 0) return 0;
        if (atWindowBottom && _windowEnd >= _chapterGroups.Count) return 1;

        var first = _chapterFirstIndex[_windowStart];
        var rows = new List<(int Index, double Top, double Height)>();
        foreach (var item in _paragraphList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            var index = _paragraphList.IndexFromContainer(item);
            var top = item.TranslatePoint(default, scrollViewer)?.Y;
            if (index >= 0 && top is { } y && item.Bounds.Height > 0)
                rows.Add((first + index, y, item.Bounds.Height));
        }

        if (rows.Count == 0) return null;
        rows.Sort((a, b) => a.Index.CompareTo(b.Index));

        double PositionAt(double y)
        {
            foreach (var row in rows)
            {
                if (y < row.Top + row.Height)
                    return row.Index + Math.Clamp((y - row.Top) / row.Height, 0, 0.999);
            }

            return rows[^1].Index + 0.999;
        }

        // The line's height depends on the fraction it produces. Its slope is tiny, so a few rounds settle it.
        double count = _paragraphs.Count;
        var fraction = PositionAt(0) / count;
        for (var i = 0; i < 4; i++)
            fraction = PositionAt(fraction * scrollViewer.Viewport.Height) / count;

        return Math.Clamp(fraction, 0, 1);
    }

    private int ParagraphIndexAt(double fraction) =>
        Math.Clamp((int)(fraction * _paragraphs.Count), 0, _paragraphs.Count - 1);

    /// <summary>Scrolls so the reading line for <paramref name="fraction"/> lands where the thumb points.</summary>
    private async Task ScrollReadingLineToAsync(double fraction)
    {
        if (_paragraphList == null || _paragraphs.Count == 0) return;

        var request = ++_readingLineRequest;
        var index = ParagraphIndexAt(fraction);
        EnsureParagraphInWindow(index, fraction);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var windowIndex = index - _chapterFirstIndex[_windowStart];
            if (windowIndex < 0 || windowIndex >= _windowedItems.Count) return;
            _paragraphList.ScrollIntoView(windowIndex);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            if (request != _readingLineRequest) return; // the thumb has moved on since
            if (TryPlaceReadingLine(fraction)) break;
        }
    }

    /// <summary>Positions an already-built paragraph on the reading line. False if it has no container yet.</summary>
    private bool TryPlaceReadingLine(double fraction)
    {
        EnsureScrollTrackingAttached();
        if (_paragraphList == null || _paragraphScrollViewer == null) return false;

        var index = ParagraphIndexAt(fraction);
        if (_paragraphList.ContainerFromIndex(index - _chapterFirstIndex[_windowStart]) is not ListBoxItem item) return false;
        if (item.TranslatePoint(default, _paragraphScrollViewer)?.Y is not { } top) return false;

        var within = Math.Clamp(fraction * _paragraphs.Count - index, 0, 1) * item.Bounds.Height;
        var desired = _paragraphScrollViewer.Offset.Y + top + within -
                      fraction * _paragraphScrollViewer.Viewport.Height;
        var max = Math.Max(0, _paragraphScrollViewer.Extent.Height - _paragraphScrollViewer.Viewport.Height);
        _paragraphScrollViewer.Offset = new Vector(_paragraphScrollViewer.Offset.X, Math.Clamp(desired, 0, max));
        return true;
    }

    private void ScrollToFraction(double fraction)
    {
        if (_paragraphList == null || _paragraphs.Count == 0) return;
        fraction = Math.Clamp(fraction, 0, 1);

        if (IsInfiniteScrollDisabled)
        {
            if (_paragraphScrollViewer is not { } sv) return;
            var scrollable = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
            sv.Offset = new Vector(sv.Offset.X, fraction * scrollable);
            return;
        }

        if (_isDraggingProgressBar && _paragraphScrollViewer != null && _virtualHeights.Length > 0)
        {
            FollowThumb(fraction);
            return;
        }

        _thumbRestTimer?.Stop();

        if (fraction <= 0 && _paragraphScrollViewer != null)
        {
            _readingLineRequest++;
            EnsureParagraphInWindow(0, 0);
            _paragraphScrollViewer.Offset = new Avalonia.Vector(0, 0);
            return;
        }

        if (fraction >= 1 && _paragraphScrollViewer != null)
        {
            _readingLineRequest++;
            EnsureParagraphInWindow(_paragraphs.Count - 1, 1);
            _paragraphList.UpdateLayout(); // the extent below must include what was just built
            var scrollableHeight = _paragraphScrollViewer.Extent.Height - _paragraphScrollViewer.Viewport.Height;
            if (scrollableHeight > 0)
                _paragraphScrollViewer.Offset = new Avalonia.Vector(0, scrollableHeight);
            return;
        }

        _ = ScrollReadingLineToAsync(fraction);
    }

    /// <summary>
    /// Thumb held: never builds anything, so dragging stays smooth. Text that is already loaded follows the thumb;
    /// elsewhere the scroll position moves to the chapter's estimated place and the thumb-rest timer loads it.
    /// </summary>
    private void FollowThumb(double fraction)
    {
        var index = ParagraphIndexAt(fraction);
        ShowDragReference(index);
        _readingLineRequest++;

        if (IsLoadedFor(index, fraction) && TryPlaceReadingLine(fraction)) return;

        var sv = _paragraphScrollViewer!;
        var scrollable = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
        if (scrollable <= 0) return;

        var targetChapterIdx = _paragraphs[index].StartChapter - 1; // 0-based
        var virtualY = 0.0;
        for (var i = 0; i < Math.Min(targetChapterIdx, _virtualHeights.Length); i++)
            virtualY += _virtualHeights[i];
        sv.Offset = new Avalonia.Vector(0, Math.Min(virtualY, scrollable));
    }

    private void ShowDragReference(int index)
    {
        if (DataContext is not ScriptureViewModel vm) return;

        // Headings carry the previous verse number, so name the first verse text at or after the spot.
        var paragraph = _paragraphs[index];
        for (var i = index; i < _paragraphs.Count && _paragraphs[i].StartChapter == paragraph.StartChapter; i++)
        {
            if (!_paragraphs[i].IsBodyText) continue;
            paragraph = _paragraphs[i];
            break;
        }

        vm.Header = $"{vm.BookTitle} {paragraph.StartChapter}:{paragraph.StartVerse}";
    }

    // Restarted only by real movement: a resting finger still jitters by a pixel or two.
    private void ArmThumbRest(double y)
    {
        if (_thumbRestTimer is { IsEnabled: true } && Math.Abs(y - _thumbRestY) < ThumbRestSlop) return;

        _thumbRestY = y;
        if (_thumbRestTimer == null)
        {
            _thumbRestTimer = new DispatcherTimer { Interval = ThumbRestDelay };
            _thumbRestTimer.Tick += (_, _) =>
            {
                _thumbRestTimer!.Stop();
                if (_isDraggingProgressBar) _ = ScrollReadingLineToAsync(_lastDragFraction);
            };
        }

        _thumbRestTimer.Stop();
        _thumbRestTimer.Start();
    }

    private void BeginRailPress(Point point)
    {
        var thumb = _scrollRail!.ThumbRect;
        _isPressedOnTrack = true;
        _dragStartY = point.Y;
        // Grabbed by the thumb, it moves with the pointer; pressed on the track, it comes to the pointer.
        // The thumb's touch area is taller than the thumb, so a press in that margin still grabs it without a jump.
        var grabHalf = Math.Max(thumb.Height, ChapterScrollRail.TouchTargetSize) / 2;
        _railGrabOffset = Math.Abs(point.Y - thumb.Center.Y) <= grabHalf && _scrollRail.HitTestThumb(point) ? point.Y - thumb.Center.Y : 0;
    }

    private void OnProgressTrackPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_scrollRail == null) return;
        BeginRailPress(e.GetPosition(_scrollRail));
        e.Pointer.Capture(_scrollRail);
        // Keep the scrollbar visible while interaction is in progress.
        ShowScrollRail();
        e.Handled = true;
    }

    private void OnProgressTrackPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPressedOnTrack || _scrollRail == null) return;
        DragRailTo(e.GetPosition(_scrollRail).Y);
        e.Handled = true;
    }

    private void DragRailTo(double y)
    {
        if (_scrollRail == null) return;

        if (!_isDraggingProgressBar)
        {
            if (Math.Abs(y - _dragStartY) < 8.0) return;
            _isDraggingProgressBar = true;
            ShowScrollRail(withMarks: true);
        }

        _lastDragFraction = _scrollRail.FractionAt(y - _railGrabOffset);
        // The plain scrollbar moves over text that is already built, so there is nothing to load when it rests.
        if (!IsInfiniteScrollDisabled) ArmThumbRest(y);
        ScrollToFraction(_lastDragFraction);
        // Move the thumb immediately; content catches up when it rests or is released.
        _scrollRail.ThumbFraction = _lastDragFraction;
    }

    private void OnProgressTrackPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isPressedOnTrack) return;
        _isPressedOnTrack = false;
        e.Pointer.Capture(null);

        if (_isDraggingProgressBar)
        {
            _isDraggingProgressBar = false;
            // Flag cleared first so ScrollToFraction loads what is missing.
            ReleaseThumb();
        }

        // Restart the fade countdown after interaction ends.
        ShowScrollRail();
        e.Handled = true;
    }

    private void OnProgressTrackPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_isPressedOnTrack) return;
        var wasDragging = _isDraggingProgressBar;
        _isPressedOnTrack = false;
        _isDraggingProgressBar = false;
        ShowScrollRail();
        if (wasDragging)
            ReleaseThumb();
    }

    private void ReleaseThumb()
    {
        ScrollToFraction(_lastDragFraction);
        // The thumb may already rest where it was released, so nothing may scroll to trigger these.
        Dispatcher.UIThread.Post(() =>
        {
            RefreshReaderProgress();
            LoadNeighbours();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Runs the window extend/trim checks without waiting for a scroll event: after a thumb release or a restored
    /// position, where the offset may not change again.
    /// </summary>
    private void LoadNeighbours()
    {
        if (_isAdjustingWindow) return;
        CheckWindowExtend();
        var v = ++_windowCheckVersion;
        _ = Task.Delay(50).ContinueWith(_ =>
        {
            if (_windowCheckVersion != v) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_windowCheckVersion == v)
                    CheckWindowBounds();
            }, DispatcherPriority.Loaded);
        }, TaskScheduler.Default);
    }

    // ── Scroll rail fade ─────────────────────────────────────────────────────

    private void OnListBoxTapped(object? sender, TappedEventArgs e) => ShowScrollRail();

    private void OnProgressTrackPointerEntered(object? sender, PointerEventArgs e)
    {
        if (PlatformHelper.IsDesktop)
            ShowScrollRail();
    }

    private void OnProgressTrackPointerExited(object? sender, PointerEventArgs e)
    {
        if (PlatformHelper.IsDesktop && _scrollRail?.IsRevealed == true)
            ShowScrollRail();
    }

    /// <summary>
    /// Shows the rail and restarts its fade countdown. Chapter lines stay until the whole rail has faded, so they
    /// never leave ahead of the thumb.
    /// </summary>
    private void ShowScrollRail(bool withMarks = false)
    {
        if (_scrollRail == null) return;

        _scrollRail.ShowMarks = withMarks || (_scrollRail.IsRevealed && _scrollRail.ShowMarks);
        _scrollRail.IsRevealed = true;
        _scrollRail.IsHitTestVisible = true;
        _railLastUsedTicks = Environment.TickCount64;
        ScheduleRailFade(RailIdleMs);
    }

    // One pending check at a time: scroll events only move the timestamp, so they stay allocation-free.
    private void ScheduleRailFade(long delayMs)
    {
        if (_railFadeScheduled) return;
        _railFadeScheduled = true;
        _ = Task.Delay((int)delayMs).ContinueWith(
            _ => Dispatcher.UIThread.Post(FadeScrollRailIfIdle), TaskScheduler.Default);
    }

    private void FadeScrollRailIfIdle()
    {
        _railFadeScheduled = false;
        if (_scrollRail == null) return;

        var now = Environment.TickCount64;
        // A touch press hands the capture from the rail to the ink grid, which clears _isPressedOnTrack.
        if (_isPressedOnTrack || _isDraggingProgressBar || _isTouchPanningScrollbar ||
            (PlatformHelper.IsDesktop && _scrollRail.IsPointerOver))
            _railLastUsedTicks = now;

        var remaining = _railLastUsedTicks + RailIdleMs - now;
        if (remaining > 0)
        {
            ScheduleRailFade(remaining);
            return;
        }

        _scrollRail.IsRevealed = false;
        if (!PlatformHelper.IsDesktop)
            _scrollRail.IsHitTestVisible = false;
    }

    // Bring each picker list's selected item into view when the flyout opens, so the current
    // book / chapter / verse is visible instead of the user having to scroll to find it.
    private void OnLookupFlyoutOpened(object? sender, EventArgs e)
    {
        if (sender is not Flyout { Content: Control content }) return;

        Dispatcher.UIThread.Post(() =>
        {
            foreach (var list in content.GetVisualDescendants().OfType<ListBox>())
            {
                if (list.SelectedItem != null)
                    list.ScrollIntoView(list.SelectedItem);
            }
        }, DispatcherPriority.Loaded);
    }

    // The picker flyout is a three-column dialog, 938dip at its natural size. It shrinks to fit the view (see
    // OnLookupFlyoutOpening), but its columns need ~185dip (book names like "Deuteronomy") and ~220dip (three
    // 66dip tiles plus scrollbar) to stay usable, which works out at a view width of ~745dip. Below that
    // (phones, small tablets) the header button's flyout is detached and the full-screen CompactLookupOverlay
    // opens instead.
    private const double CompactLookupBreakpointDip = 745;

    private const double LookupFlyoutNaturalWidthDip = 938;
    private const double LookupFlyoutEdgeMarginDip = 16;

    // Fit the dialog inside this view and keep it from hanging off the right edge. The flyout is anchored to the
    // header button's left edge, so on a tablet (~800dip portrait) a 938dip panel would run off-screen, taking the
    // verse column and the Go button with it. Shrink it to the view, then slide it left if it still overhangs.
    private void OnLookupFlyoutOpening(object? sender, EventArgs e)
    {
        if (sender is not Flyout { Content: Border panel } flyout || _headerLookupButton == null) return;

        var viewWidth = Bounds.Width;
        if (viewWidth <= 0) return;

        var width = Math.Min(LookupFlyoutNaturalWidthDip, viewWidth - 2 * LookupFlyoutEdgeMarginDip);
        panel.Width = width;

        var buttonLeft = _headerLookupButton.TranslatePoint(default, this)?.X ?? 0;
        var desiredLeft = Math.Clamp(buttonLeft, LookupFlyoutEdgeMarginDip, viewWidth - width - LookupFlyoutEdgeMarginDip);
        flyout.HorizontalOffset = desiredLeft - buttonLeft;
    }

    // Keep the app menu above the system navigation bar. The popup covers the whole window, which on Android
    // runs edge-to-edge, so a tall menu (phones) ran under the bar. Cap its height to the room between the
    // button and the bottom safe area; the menu scrolls inside that.
    private const double AppMenuBottomMarginDip = 12;

    private void OnAppMenuFlyoutOpening(object? sender, EventArgs e)
    {
        if (sender is not Flyout { Content: ScrollViewer scroll } || _appMenuButton == null) return;

        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;

        var buttonBottom = _appMenuButton.TranslatePoint(new Point(0, _appMenuButton.Bounds.Height), top)?.Y ?? 0;
        var bottomInset = top.InsetsManager?.SafeAreaPadding.Bottom ?? 0;
        var available = top.Bounds.Height - buttonBottom - bottomInset - AppMenuBottomMarginDip;
        scroll.MaxHeight = Math.Max(160, available);
    }

    private Flyout? _lookupFlyout;

    // Attach the flyout when wide, detach it when narrow. Button.Flyout opens itself on click, so detaching
    // is what stops it opening; OnHeaderLookupButtonClick then shows the overlay.
    private void UpdateLookupPickerMode(double width)
    {
        if (_headerLookupButton == null || width <= 0) return;

        _lookupFlyout ??= _headerLookupButton.Flyout as Flyout;
        var compact = width < CompactLookupBreakpointDip;
        var desired = compact ? null : _lookupFlyout;
        if (!ReferenceEquals(_headerLookupButton.Flyout, desired))
            _headerLookupButton.Flyout = desired;
    }

    // Full toolbar (title min width 230 + five icon buttons + journal chip) needs ~670dip. Below this width the
    // secondary actions move into the overflow menu and the title is allowed to shrink, so nothing overlaps it.
    private const double CompactHeaderBreakpointDip = 700;

    private bool _isCompactHeader;
    private string? _activeJournalName;

    private void UpdateHeaderLayout(double width)
    {
        if (width <= 0) return;

        var compact = width < CompactHeaderBreakpointDip;
        var overflow = this.FindControl<Button>("OverflowMenuButton");
        var readingButton = this.FindControl<Button>("BibleReadingButton");
        var toolbar = this.FindControl<Grid>("HeaderToolbarGrid");

        _isCompactHeader = compact;

        // The secondary pane has no split toggle, and its Bible Reading button isn't wired to anything, so it has
        // nothing worth an overflow menu.
        if (_splitViewToggle != null) _splitViewToggle.IsVisible = !compact && !_isSecondaryPane;
        if (readingButton != null) readingButton.IsVisible = !compact;
        if (overflow != null) overflow.IsVisible = compact && !_isSecondaryPane;
        if (this.FindControl<Button>("OverflowSplitViewItem") is { } splitItem) splitItem.IsVisible = !_isSecondaryPane;

        if (toolbar != null) toolbar.ColumnSpacing = compact ? 2 : 8;
        if (_headerLookupButton != null)
        {
            _headerLookupButton.MinWidth = compact ? 0 : 230;
            if (compact)
                _headerLookupButton.Padding = new Thickness(8, 8);
            else
                _headerLookupButton.ClearValue(TemplatedControl.PaddingProperty);   // back to the m3-title style's padding
        }
        ApplyActiveJournalLabel();
    }

    private void OnOverflowFlyoutOpening(object? sender, EventArgs e)
    {
        if (this.FindControl<TextBlock>("OverflowSplitViewText") is { } text)
            text.Text = _splitViewToggle?.IsChecked == true ? "Close split view" : "Split view";
    }

    private void OnOverflowSplitViewClick(object? sender, RoutedEventArgs e)
    {
        HideOverflowMenu();
        // Flip the (hidden) toggle: its IsCheckedChanged handler is the single path that raises SplitToggled.
        if (_splitViewToggle != null)
            _splitViewToggle.IsChecked = _splitViewToggle.IsChecked != true;
    }

    private void OnOverflowBibleReadingClick(object? sender, RoutedEventArgs e)
    {
        HideOverflowMenu();
        BibleReadingRequested?.Invoke(this, EventArgs.Empty);
    }

    private void HideOverflowMenu() =>
        (this.FindControl<Button>("OverflowMenuButton")?.Flyout as Flyout)?.Hide();

    private void OnHeaderLookupButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_headerLookupButton?.Flyout != null) return;   // wide: the flyout handles it
        if (this.FindControl<Grid>("CompactLookupOverlay") is not { } overlay) return;

        overlay.IsVisible = true;
        SetCompactLookupStep(0);
    }

    // Shows one step (0 = book, 1 = chapter, 2 = verse) and scrolls its list to the current selection.
    private void SetCompactLookupStep(int step)
    {
        var toggles = new[] { "CompactStepBook", "CompactStepChapter", "CompactStepVerse" }
            .Select(n => this.FindControl<ToggleButton>(n)).ToArray();
        var lists = new[] { "CompactLookupBooksList", "CompactLookupChaptersList", "CompactLookupVersesList" }
            .Select(n => this.FindControl<ListBox>(n)).ToArray();

        for (var i = 0; i < toggles.Length; i++)
            if (toggles[i] != null) toggles[i]!.IsChecked = i == step;

        // Post so the newly visible list has been laid out before scrolling it.
        Dispatcher.UIThread.Post(() =>
        {
            if (lists[step] is { SelectedItem: { } selected } list)
                list.ScrollIntoView(selected);
        }, DispatcherPriority.Loaded);
    }

    private void OnCompactLookupStepClick(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && int.TryParse(tag, out var step))
            SetCompactLookupStep(step);
    }

    // Picking a book or chapter moves on to the next step (the list's Tag). Only a tap on an item counts, so
    // scrolling or programmatic selection changes don't advance.
    private void OnCompactLookupItemTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not ListBox { Tag: string tag } || !int.TryParse(tag, out var next)) return;
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) == null) return;
        SetCompactLookupStep(next);
    }

    private void OnCompactLookupCloseClick(object? sender, RoutedEventArgs e) => HideCompactLookup();

    private void HideCompactLookup()
    {
        if (this.FindControl<Grid>("CompactLookupOverlay") is { } overlay)
            overlay.IsVisible = false;
    }

    /// <summary>
    /// Dismisses this view's transient full-screen UI in response to the platform back button.
    /// Returns true if something was dismissed (the back press is consumed), false if there was nothing to close.
    /// </summary>
    public bool TryHandleBack()
    {
        if (this.FindControl<Grid>("CompactLookupOverlay") is not { IsVisible: true }) return false;

        HideCompactLookup();
        return true;
    }

    private async void OnLookupGoButtonClick(object? sender, RoutedEventArgs e)
    {
        if (_isApplyingLookupSelection) return;

        if (DataContext is not ScriptureViewModel vm) return;
        if (vm.SelectedLookupBook == null) return;
        if (vm.SelectedLookupChapter < 1 || vm.SelectedLookupVerse < 1) return;

        _isApplyingLookupSelection = true;
        try
        {
            var requestedCode = vm.SelectedLookupBook.Code;
            var requestedName = vm.SelectedLookupBook.Name;
            var requestedChapter = vm.SelectedLookupChapter;
            var requestedVerse = vm.SelectedLookupVerse;

            if (!requestedCode.Equals(vm.BookCode, StringComparison.OrdinalIgnoreCase))
            {
                var result = await vm.TryLoadBookFromApiAsync(requestedCode, requestedChapter, requestedVerse);
                if (!result.Success)
                    vm.Status = $"Could not load {requestedName} online: {result.Error}";
            }

            _paragraphs = vm.ParagraphsFor(_activeLayoutEngineVersion);
            vm.Header = $"{vm.BookTitle} {vm.SelectedLookupChapter}:{vm.SelectedLookupVerse}";

            if (requestedCode.Equals(vm.BookCode, StringComparison.OrdinalIgnoreCase))
            {
                _suppressReaderProgressSync = true;
                try { await ScrollToReferenceAsync(requestedChapter, requestedVerse); }
                finally { _suppressReaderProgressSync = false; }
            }

            _lookupFlyout?.Hide();
            HideCompactLookup();
        }
        finally
        {
            _isApplyingLookupSelection = false;
        }
    }


    /// <summary>Navigates the scroll position to the given chapter and verse.</summary>
    public Task NavigateToVerseAsync(int chapter, int verse) => ScrollToReferenceAsync(chapter, verse);

    /// <summary>
    /// Fired when the user taps a cross-reference that targets a different book.
    /// The host (AppShellView) should load the book and navigate to the verse.
    /// </summary>
    public event EventHandler<Controls.CrossRefClickedEventArgs>? CrossReferenceNavigationRequested;

    private void OnCrossReferenceClicked(object? sender, Controls.CrossRefClickedEventArgs e)
    {
        CrossReferenceNavigationRequested?.Invoke(this, e);
        e.Handled = true;
    }

    private async Task ScrollToReferenceAsync(int chapter, int verse)
    {
        if (_paragraphList == null || _paragraphs.Count == 0) return;

        // Prefer body-text paragraphs. Headings inherit a stale StartVerse from the
        // previous body paragraph and don't contain verse content, so landing on them
        // would place the user above the intended verse.
        BibleParagraph? target = null;

        if (verse == 1)
        {
            // Scroll to the very start of the chapter — the heading if one exists,
            // otherwise the drop-cap paragraph — so the big chapter number and any
            // chapter heading are visible at the top.
            target = _paragraphs.FirstOrDefault(p => p.StartChapter == chapter);
        }

        target ??= _paragraphs.LastOrDefault(p =>
            p.IsBodyText &&
            (p.StartChapter < chapter || (p.StartChapter == chapter && p.StartVerse <= verse)));

        // Fallback: include non-body paragraphs if no body text matched.
        target ??= _paragraphs.LastOrDefault(p =>
            p.StartChapter < chapter || (p.StartChapter == chapter && p.StartVerse <= verse));

        target ??= _paragraphs.FirstOrDefault(p =>
            p.StartChapter > chapter || (p.StartChapter == chapter && p.StartVerse >= verse));

        target ??= _paragraphs.LastOrDefault();
        if (target == null)
            return;

        var targetIndex = FindParagraphIndex(target);
        _readingLineRequest++;
        EnsureParagraphInWindow(targetIndex, 0);

        // Retry loop: re-issue ScrollIntoView on each attempt so that it fires after
        // the ListBox has applied a newly-changed ItemsSource (book navigation) and
        // after the virtualized container is realized in the visual tree.
        ListBoxItem? item = null;
        for (var attempt = 0; attempt < 5 && item == null; attempt++)
        {
            var windowIndex = targetIndex - _chapterFirstIndex[_windowStart];
            if (windowIndex < 0 || windowIndex >= _windowedItems.Count) return;
            _paragraphList.ScrollIntoView(windowIndex);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            item = _paragraphList.ContainerFromIndex(targetIndex - _chapterFirstIndex[_windowStart]) as ListBoxItem;
        }

        if (item == null)
            return;

        EnsureScrollTrackingAttached();
        if (_paragraphScrollViewer == null)
            return;

        var itemTopInViewport = item.TranslatePoint(default, _paragraphScrollViewer)?.Y;
        if (!itemTopInViewport.HasValue)
            return;

        var desiredY = _paragraphScrollViewer.Offset.Y + itemTopInViewport.Value;
        var maxY = Math.Max(0, _paragraphScrollViewer.Extent.Height - _paragraphScrollViewer.Viewport.Height);
        desiredY = Math.Clamp(desiredY, 0, maxY);

        _paragraphScrollViewer.Offset = new Vector(_paragraphScrollViewer.Offset.X, desiredY);

        // Reset outer horizontal scroll so navigation always shows the column's left edge.
        // Without this, a previous horizontal pan leaves the chapter heading off-screen.
        if (_contentHScrollContainer != null)
            _contentHScrollContainer.Offset = new Vector(_journalHomePanX, 0);

        // Say where we landed. Loading a book shows its first chapter for a moment, which reader-progress
        // sync records as the current position, and a jump that leaves the offset where it was (one chapter
        // loaded at a time) raises no ScrollChanged to correct it.
        if (DataContext is ScriptureViewModel vm)
        {
            vm.Header = $"{vm.BookTitle} {chapter}:{verse}";
            vm.UpdateLookupFromReaderProgress(chapter, verse);
        }
    }

    /// <summary>
    /// Single visual-tree walk returning both the topmost visible paragraph (any type)
    /// and the topmost visible body-text paragraph. Called once per scroll event so
    /// callers don't duplicate the expensive GetVisualDescendants traversal.
    /// </summary>
    private (BibleParagraph? Top, double TopOffset, BibleParagraph? TopBodyText) GetTopVisibleParagraphsOnce()
    {
        if (_paragraphList == null)
            return (null, 0, null);

        var candidates = _paragraphList.GetVisualDescendants()
            .OfType<ListBoxItem>()
            .Select(item => new
            {
                Top = item.TranslatePoint(default, _paragraphList)?.Y,
                Height = item.Bounds.Height,
                Paragraph = item.DataContext as BibleParagraph
            })
            .Where(x => x.Paragraph != null && x.Top.HasValue && x.Height > 0)
            .Select(x => new
            {
                Paragraph = x.Paragraph!,
                Top = x.Top!.Value,
                x.Height
            })
            // A paragraph needs at least a small visible sliver — not just >0 — to count as
            // "topmost." Without this, a chapter jump that top-aligns the target paragraph to
            // exactly Y=0 can be beaten by the previous chapter's trailing paragraph if it has
            // a sub-pixel negative Top from layout rounding, showing the old chapter/verse in
            // the header right after navigating. This also makes normal scroll resolve to the
            // next paragraph a few pixels sooner at any boundary, not just post-navigation.
            .Where(x => x.Top + x.Height > TopVisibleEpsilonPx)
            .OrderBy(x => x.Top)
            .ToList();

        if (candidates.Count == 0)
            return (null, 0, null);

        var first = candidates[0];
        var topOffset = Math.Clamp(-first.Top / first.Height, 0, 1);

        // Find topmost body-text paragraph in the same pass.
        BibleParagraph? topBodyText = null;
        foreach (var candidate in candidates)
        {
            if (!candidate.Paragraph.IsBodyText)
                continue;

            // Skip mostly-scrolled-off drop-cap paragraphs so the large visual gap at
            // the top of a chapter doesn't anchor the verse to the wrong paragraph.
            var visibleFraction = Math.Clamp((candidate.Top + candidate.Height) / candidate.Height, 0.0, 1.0);
            if (visibleFraction < 0.15 && candidate.Paragraph.HasChapterDropCap)
                continue;

            topBodyText = candidate.Paragraph;
            break;
        }

        // Fallback: first body-text paragraph even if mostly off-screen.
        if (topBodyText == null)
            topBodyText = candidates.FirstOrDefault(x => x.Paragraph.IsBodyText)?.Paragraph;

        return (first.Paragraph, topOffset, topBodyText);
    }

    private int FindParagraphIndex(BibleParagraph paragraph)
    {
        if (_paragraphIndexByRef != null && _paragraphIndexByRef.TryGetValue(paragraph, out var refIndex))
            return refIndex;

        // Fallback for PrepareForDisplay copies that differ only in EffectivePoetryLevel
        // (poetry paragraphs under layout engine v2). Match by stable identity fields.
        for (var i = 0; i < _paragraphs.Count; i++)
        {
            var p = _paragraphs[i];
            if (p.StartChapter == paragraph.StartChapter
                && p.StartVerse == paragraph.StartVerse
                && p.IsHeading == paragraph.IsHeading)
                return i;
        }

        return -1;
    }

    /// <summary>
    /// Rebuilds _chapterGroups and _paragraphChapterInfo from _paragraphs.
    /// O(N) in paragraph count. Call whenever _paragraphs changes.
    /// </summary>
    private void RebuildChapterGroups()
    {
        (_chapterGroups, _paragraphChapterInfo) = ChapterGroupBuilder.Build(_paragraphs);
        _chapterStartY.Clear();
        _chapterLocalTops.Clear();
        _measuredChapterHeights.Clear();
        InitializeVirtualHeights();

        var index = new Dictionary<BibleParagraph, int>(_paragraphs.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < _paragraphs.Count; i++)
            index[_paragraphs[i]] = i;
        _paragraphIndexByRef = index;

        _chapterFirstIndex = new int[_chapterGroups.Count];
        for (var i = 1; i < _chapterGroups.Count; i++)
            _chapterFirstIndex[i] = _chapterFirstIndex[i - 1] + _chapterGroups[i - 1].Count;

        double total = Math.Max(1, _paragraphs.Count);
        _scrollRail?.SetChapters(_chapterGroups
            .Select((group, i) => new ChapterRailLayout.Chapter(group[0].StartChapter, _chapterFirstIndex[i] / total))
            .ToList());
    }

    /// <summary>
    /// Pre-estimates heights for all chapters in the book using paragraph count.
    /// Sets the full-book virtual scroll extent so the thumb represents true position.
    /// Called on book load; spacer heights are then adjusted as chapters enter/exit the window.
    /// </summary>
    private void InitializeVirtualHeights()
    {
        _virtualHeights = new double[_chapterGroups.Count];
        for (var i = 0; i < _chapterGroups.Count; i++)
            _virtualHeights[i] = EstimateChapterHeight(i + 1);
        _topSpacerHeight = 0;
        _bottomSpacerHeight = _virtualHeights.Sum();
        UpdateSpacers();
    }

    private void UpdateSpacers()
    {
        // Heights only — the window range is pushed with the viewport in OnParagraphScrollChanged,
        // because UpdateSpacers runs before the _windowStart/_windowEnd updates in TrimWindowTop
        // and ExtendWindowDown, and is skipped entirely on some Extend paths.
        _scrollMinimap?.SetChapterHeights(BuildBestKnownChapterHeights());

        if (_virtualScrollPanel == null) return;
        _virtualScrollPanel.TopPadding = _topSpacerHeight;
        _virtualScrollPanel.BottomPadding = _bottomSpacerHeight;
    }

    /// <summary>
    /// Blends _virtualHeights (paragraphCount×60px estimates — documented elsewhere as up to
    /// 10–100× wrong for Psalms, whose paragraph density is wildly non-uniform) with actual
    /// measured heights wherever available: _measuredChapterHeights for chapters that have
    /// already been trimmed once, and a fresh live measurement for chapters currently in the
    /// window. Without this, the minimap's chapter-strip (built from raw virtual heights) and
    /// its viewport band (built from the ScrollViewer's real Offset/Extent, which reflects
    /// actual measured heights for loaded content) disagree — most visibly for Psalms — because
    /// they're proportioned from two different, inconsistent height sources.
    /// </summary>
    private double[] BuildBestKnownChapterHeights()
    {
        var heights = (double[])_virtualHeights.Clone();

        foreach (var (chapter, height) in _measuredChapterHeights)
        {
            var idx = chapter - 1;
            if (idx >= 0 && idx < heights.Length)
                heights[idx] = height;
        }

        foreach (var (chapter, height) in MeasureWindowChapterHeights())
        {
            var idx = chapter - 1;
            if (idx >= 0 && idx < heights.Length)
                heights[idx] = height;
        }

        return heights;
    }

    /// <summary>
    /// Single visual-tree pass measuring the total realized height of each chapter currently
    /// in the window — grouped like RebuildParagraphTopCache, not one walk per chapter.
    /// </summary>
    private Dictionary<int, double> MeasureWindowChapterHeights()
    {
        var result = new Dictionary<int, double>();
        if (_paragraphList == null)
            return result;

        foreach (var item in _paragraphList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (item.DataContext is not BibleParagraph para) continue;

            // Read the chapter off the paragraph rather than via _paragraphChapterInfo.
            // That dictionary uses default (structural) record equality and is keyed by the
            // ORIGINAL paragraphs, but a ListBoxItem's DataContext is the PrepareForDisplay
            // copy, which differs in EffectivePoetryLevel for poetry — so the lookup silently
            // missed ~94% of rows in Psalms and every chapter measured ~10x too small.
            // ChapterGroupBuilder assigns Chapter straight from StartChapter, so this is the
            // same value by construction, minus the identity hazard.
            result[para.StartChapter] = result.GetValueOrDefault(para.StartChapter) + item.Bounds.Height;
        }

        return result;
    }

    /// <summary>
    /// Resets the scroll window to the first N chapters that fill 3× viewport height.
    /// Call whenever _paragraphs / _chapterGroups changes.
    /// </summary>
    private void ReinitializeWindow()
    {
        _isAdjustingWindow = true;
        ClearPendingUpExtend();
        _topCacheDirty = true;
        try
        {
            // Evict loaded chapters so AppShellView removes their strokes before the
            // window is rebuilt. Without this, stale strokes from the old window remain
            // in _cachedStrokes while _chapterStartY is empty, causing them to render
            // with delta=0 at their old content coordinates over the new viewport.
            for (var i = _windowStart; i < _windowEnd; i++)
            {
                ChapterExitedWindow?.Invoke(this, i + 1);   // 1-based
                _scrollMinimap?.FlashChapter(i + 1, entered: false);
            }

            _windowedItems.Clear();
            _windowStart = 0;
            _windowEnd   = 0;
            _chapterStartY.Clear();
            _chapterLocalTops.Clear();
            _measuredChapterHeights.Clear();

            if (_chapterGroups.Count == 0) return;

            // Reset spacer heights — window restarts from the top.
            _topSpacerHeight = 0;
            _bottomSpacerHeight = _virtualHeights.Length > 0 ? _virtualHeights.Sum() : 0;
            UpdateSpacers();

            if (IsInfiniteScrollDisabled)
            {
                SetSingleChapterWindow(1);
                return;
            }

            // Wait for viewport to be known; if not yet, use a fallback.
            var vpHeight = _paragraphScrollViewer?.Viewport.Height;
            var targetHeight = (vpHeight > 0 ? vpHeight.Value : 800) * 3;
            ExtendWindowDown(targetHeight);
        }
        finally
        {
            _isAdjustingWindow = false;
        }
    }

    private const string LegacyParagraphTemplate = "ParagraphTemplateLegacy";

    // The key of the list's item template. This is also the XAML's default: what a view with no journal uses.
    private string _paragraphTemplate = "ParagraphTemplateV5";

    // There is one template per generation of the layout engine: v1 and v2, v3 and v4, v5. A journal keeps rendering
    // with the one it was saved under, so its ink anchors stay exactly where they were drawn.
    private void ApplyParagraphTemplateForLayout()
    {
        if (_paragraphList == null) return;

        var key = _activeLayoutEngineVersion switch
        {
            >= JournalLayout.TypographyVersion => "ParagraphTemplateV5",
            >= 3 => "ParagraphTemplateV3AndV4",
            _ => LegacyParagraphTemplate
        };
        if (key == _paragraphTemplate) return;

        if (!this.TryFindResource(key, out var resource) || resource is not Avalonia.Controls.Templates.IDataTemplate template)
            return;

        _paragraphList.ItemTemplate = template;
        _paragraphTemplate = key;
        UpdateResponsiveRightMargin(); // the right margin moves between list padding (legacy) and the item gutter (v3 on)
    }

    // Applies layout-version-dependent display flags before adding to _windowedItems.
    // Returns the original reference when no modification is needed so ReferenceEquals
    // in FindParagraphIndex can still identify the paragraph in _paragraphs.
    private BibleParagraph PrepareForDisplay(BibleParagraph para)
    {
        if (_activeLayoutEngineVersion >= JournalLayout.TypographyVersion) return para;

        var poetryLevel = para.IsPoetry && _activeLayoutEngineVersion >= 2 ? para.PoetryIndentLevel : 0;
        var titleOnBaseline = _activeLayoutEngineVersion >= JournalLayout.TitleBaselineVersion
            && para.IsHeading && para.HasChapterDropCap;

        if (para.EffectivePoetryLevel == poetryLevel && para.ChapterTitleOnBaseline == titleOnBaseline)
            return para;
        return para with { EffectivePoetryLevel = poetryLevel, ChapterTitleOnBaseline = titleOnBaseline };
    }

    /// <summary>
    /// Replaces the window with exactly the given chapter and zero virtual spacers, so the
    /// ScrollViewer's scrollable extent equals that chapter's content height alone — native
    /// scrolling has nothing to scroll into beyond it. Used when infinite scroll is disabled.
    /// Assumes any previously loaded window has already been torn down (exit events fired,
    /// _windowedItems/_windowStart/_windowEnd cleared to empty) by the caller.
    /// </summary>
    private void SetSingleChapterWindow(int chapter)
    {
        var groupIdx = Math.Clamp(chapter - 1, 0, Math.Max(0, _chapterGroups.Count - 1));

        _windowStart = groupIdx;
        _windowEnd = groupIdx;
        _windowedItems.AddRange(_chapterGroups[groupIdx].Select(PrepareForDisplay));
        _windowEnd = groupIdx + 1;

        _topSpacerHeight = 0;
        _bottomSpacerHeight = 0;
        UpdateSpacers();

        ChapterEnteredWindow?.Invoke(this, groupIdx + 1);
    }

    /// <summary>
    /// Adds chapters at the bottom of the window until the added content height
    /// reaches targetHeight or the end of the book is reached.
    /// Fires ChapterEnteredWindow for each chapter added.
    /// </summary>
    private void ExtendWindowDown(double targetHeight = 0)
    {
        _topCacheDirty = true;
        double added = 0;
        while (_windowEnd < _chapterGroups.Count && (targetHeight <= 0 || added < targetHeight))
        {
            var chapter = _windowEnd + 1;   // 1-based chapter number

            // Chapter is leaving the bottom spacer — shrink it before adding items so
            // both changes are batched into one layout pass.
            if (_windowEnd < _virtualHeights.Length)
            {
                _bottomSpacerHeight = Math.Max(0, _bottomSpacerHeight - _virtualHeights[_windowEnd]);
                UpdateSpacers();
            }

            _windowedItems.AddRange(_chapterGroups[_windowEnd].Select(PrepareForDisplay));

            _windowEnd++;
            var chEst = EstimateChapterHeight(chapter);
            added += chEst;
            DbgLog($"+ch{chapter} ↓down  est={chEst:F0}px  win={_windowStart + 1}..{_windowEnd}  scrollY={_paragraphScrollViewer?.Offset.Y:F0}");
            ChapterEnteredWindow?.Invoke(this, chapter);
            _scrollMinimap?.FlashChapter(chapter, entered: true);
        }
    }

    /// <summary>
    /// Adds chapters at the top of the window. Compensates scroll offset for inserted height.
    /// Fires ChapterEnteredWindow for each chapter added.
    /// </summary>
    private void ExtendWindowUp()
    {
        if (_windowStart == 0 || _paragraphScrollViewer == null) return;

        // Refuse to re-fire while a previous up-extend's compensation is still
        // pending — CheckWindowExtend/CheckWindowBounds can both call this on
        // back-to-back scroll events (e.g. rapid touch inertia ticks) faster than
        // LayoutUpdated settles. A second call here would overwrite the pending
        // anchor and silently drop the first extend's compensation, producing a
        // visible jump once layout catches up.
        if (IsUpExtendPending)
        {
            _blockedUpExtendCount++;
            // Diagnostic only — confirms/refutes whether short-chapter books (Psalms) build up
            // a backlog of skipped extends during a fast fling, then catch up in a burst once
            // the pending anchor clears. Logged every time (not just on threshold) since these
            // are naturally rate-limited by scroll ticks.
            DbgLog($"  ↳ up-extend BLOCKED (pending, consecutive={_blockedUpExtendCount})  win={_windowStart + 1}..{_windowEnd}");
            return;
        }
        if (_blockedUpExtendCount > 0)
        {
            DbgLog($"  ↳ up-extend proceeding after {_blockedUpExtendCount} blocked attempt(s)");
            _blockedUpExtendCount = 0;
        }

        // Capture the anchor BEFORE any mutation (spacer shrink or insert) so its
        // content-space Y reflects the true pre-extend state. See ApplyPendingTopCompensation.
        CaptureUpExtendAnchor();

        _topCacheDirty = true;
        _windowStart--;
        var chapter = _windowStart + 1;     // 1-based
        var newParagraphs = _chapterGroups[_windowStart];

        // Chapter is leaving the top spacer — shrink it by virtual height estimate.
        // Any difference between virtual and actual is handled by anchor compensation below.
        if (_windowStart < _virtualHeights.Length)
        {
            _topSpacerHeight = Math.Max(0, _topSpacerHeight - _virtualHeights[_windowStart]);
            UpdateSpacers();
        }

        _windowedItems.InsertRange(0, newParagraphs.Select(PrepareForDisplay));

        DbgLog($"+ch{chapter} ↑up  [deferred anchor-compensation]  win={_windowStart + 1}..{_windowEnd}  scrollY={_paragraphScrollViewer?.Offset.Y:F0}");

        ChapterEnteredWindow?.Invoke(this, chapter);
        _scrollMinimap?.FlashChapter(chapter, entered: true);
    }

    /// <summary>
    /// Records the topmost realized paragraph and its content-space Y (Offset.Y + its
    /// viewport-relative Y) right before an up-extend mutation, so ApplyPendingTopCompensation
    /// can measure exactly how far that paragraph's real position moves as layout settles.
    /// </summary>
    private void CaptureUpExtendAnchor()
    {
        var sv = _paragraphScrollViewer;
        if (sv == null || _paragraphList == null) return;

        BibleParagraph? bestParagraph = null;
        double bestViewportY = double.MaxValue;

        foreach (var item in _paragraphList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (item.DataContext is not BibleParagraph paragraph) continue;
            var viewportY = item.TranslatePoint(default, sv)?.Y;
            if (viewportY == null) continue;
            if (viewportY.Value < bestViewportY)
            {
                bestViewportY = viewportY.Value;
                bestParagraph = paragraph;
            }
        }

        if (bestParagraph == null) return; // nothing realized yet — leave IsUpExtendPending false

        _pendingUpExtendAnchor = bestParagraph;
        _pendingUpExtendAnchorContentY = sv.Offset.Y + bestViewportY;
        _pendingUpExtendSettleTicks = 0;
    }

    /// <summary>
    /// Removes the topmost chapter from the window.
    /// Compensates scroll offset for the removed height.
    /// Fires ChapterExitedWindow.
    /// </summary>
    private void TrimWindowTop()
    {
        if (_windowEnd - _windowStart <= 1 || _paragraphScrollViewer == null) return;

        _topCacheDirty = true;
        var chapter = _windowStart + 1;     // 1-based
        var removedParagraphs = _chapterGroups[_windowStart];
        var measured  = MeasureChapterHeight(chapter);
        var estimated = EstimateChapterHeight(chapter);
        var removedHeight = measured ?? estimated;
        _measuredChapterHeights[chapter] = removedHeight;   // cache for next ExtendWindowUp

        // Update virtual heights with the actual measured value for accurate future estimates.
        if (chapter - 1 < _virtualHeights.Length)
            _virtualHeights[chapter - 1] = removedHeight;

        // Grow top spacer BEFORE removing items so both changes land in one layout pass.
        // TopPadding increase exactly cancels the item removal — no scroll compensation needed.
        _topSpacerHeight += removedHeight;
        UpdateSpacers();

        // Remove paragraphs from the start of _windowedItems.
        for (var i = 0; i < removedParagraphs.Count; i++)
            _windowedItems.RemoveAt(0);

        _windowStart++;

        // Clear stale position cache so orphaned strokes fall back to delta=0.
        _chapterStartY.Remove(chapter);
        _chapterLocalTops.Remove(chapter);

        DbgLog($"-ch{chapter} ↑trim  ht={removedHeight:F0}px [{(measured.HasValue ? "meas" : "est ")}]  spacer={_topSpacerHeight:F0}px  win={_windowStart}..{_windowEnd}  scrollY={_paragraphScrollViewer?.Offset.Y:F0}");

        ChapterExitedWindow?.Invoke(this, chapter);
        _scrollMinimap?.FlashChapter(chapter, entered: false);
        // NOTE: no scroll offset compensation is needed here — VirtualScrollPanel.TopPadding
        // absorbs the removed height, so the extent stays put.
    }

    /// <summary>
    /// Removes the bottommost chapter from the window.
    /// No scroll offset compensation needed (removing from end doesn't shift content).
    /// Fires ChapterExitedWindow.
    /// </summary>
    private void TrimWindowBottom()
    {
        if (_windowEnd - _windowStart <= 1) return;

        _topCacheDirty = true;
        _windowEnd--;
        var chapter = _windowEnd + 1;       // 1-based
        var removedParagraphs = _chapterGroups[_windowEnd];

        var measured = MeasureChapterHeight(chapter);
        var removedHeight = measured ?? EstimateChapterHeight(chapter);

        // Update virtual heights with actual measured value for accurate future estimates.
        if (chapter - 1 < _virtualHeights.Length)
            _virtualHeights[chapter - 1] = removedHeight;

        // Grow bottom spacer (content removing from below viewport — no scroll jump).
        _bottomSpacerHeight += removedHeight;
        UpdateSpacers();

        for (var i = 0; i < removedParagraphs.Count; i++)
            _windowedItems.RemoveAt(_windowedItems.Count - 1);

        // Clear stale position cache so orphaned strokes fall back to delta=0.
        _chapterStartY.Remove(chapter);
        _chapterLocalTops.Remove(chapter);

        DbgLog($"-ch{chapter} ↓trim  ht={removedHeight:F0}px  spacer={_bottomSpacerHeight:F0}px  win={_windowStart + 1}..{_windowEnd}  scrollY={_paragraphScrollViewer?.Offset.Y:F0}");
        ChapterExitedWindow?.Invoke(this, chapter);
        _scrollMinimap?.FlashChapter(chapter, entered: false);
    }

    // ── Debug overlay helpers ────────────────────────────────────────────────

    public void ShowScrollDebugOverlay(bool show = true)
    {
        if (_scrollDebugOverlay != null) _scrollDebugOverlay.IsVisible = show;
        if (_debugToggleButton  != null) _debugToggleButton.IsVisible  = !show;
        if (_scrollDebugMenuToggle != null && _scrollDebugMenuToggle.IsChecked != show)
            _scrollDebugMenuToggle.IsChecked = show;
        if (show) DbgUpdateStats();
    }

    private void OnScrollDebugToggleChanged(object? sender, RoutedEventArgs e)
        => ShowScrollDebugOverlay(_scrollDebugMenuToggle?.IsChecked == true);

    private void OnDebugToggleClick(object? sender, RoutedEventArgs e)
        => ShowScrollDebugOverlay(true);

    private void OnDebugOverlayClose(object? sender, RoutedEventArgs e)
        => ShowScrollDebugOverlay(false);

    private void OnTrimThresholdChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (e.NewValue is { } value)
            _trimThresholdMultiplier = (double)value;
    }

    private void OnIdlePreloadTargetChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (e.NewValue is { } value)
            _idlePreloadTargetMultiplier = (double)value;
    }

    // Stable tag so `adb logcat | grep MBA_SCROLL` isolates this from everything else.
    // Console.WriteLine (not Debug.WriteLine) so it survives Release-build device testing.
    private const string ScrollLogTag = "MBA_SCROLL";

    // Master off switch for all scroll/margin/H-scroll debug logging (DbgLog, MarginLog,
    // HScrollDiagLog, and the raw Console.WriteLine calls scattered near them). Off by
    // default because this fires at scroll-event/animation-tick frequency and floods the
    // console; flip to true and rebuild when chasing a scroll/inertia/margin-pan bug.
    private static readonly bool EnableScrollDebugLogging = false;

    // Debug Logs "Trace scroll events" toggle: see ScrollTrace. Call sites guard with ScrollTrace.Enabled.
    private readonly int _traceId = ScrollTrace.NextViewId();
    private double _traceFlingSign;   // direction of the fling in flight (+1 down), for flagging reversals

    private void Trace(string msg) => ScrollTrace.Add($"v{_traceId} {msg}");

    private void DbgLog(string msg)
    {
        if (ScrollTrace.Enabled) Trace($"win  {msg}");
        if (!EnableScrollDebugLogging) return;
        var ts = DateTime.Now.ToString("HH:mm:ss.fff");
        Console.WriteLine($"[{ScrollLogTag}] {ts} {msg}");
        _dbgEvents.Insert(0, $"{ts} {msg}");
        while (_dbgEvents.Count > 40)
            _dbgEvents.RemoveAt(_dbgEvents.Count - 1);

        // Mirror into the app-wide sync debug log too, so it survives overlay
        // close/app restart and is retrievable via DebugLogsView's copy button —
        // same sink MarginLog/HScrollDiagLog already use for the same reason.
        if (DataContext is ScriptureViewModel vm)
            vm.AppVM.AppendSyncDebugLog($"[Scroll] {msg}");
    }

    private void DbgUpdateStats()
    {
        if (_dbgStats == null || _scrollDebugOverlay?.IsVisible != true) return;
        var off = _paragraphScrollViewer?.Offset.Y ?? 0;
        var ext = _paragraphScrollViewer?.Extent.Height ?? 0;
        var vp  = _paragraphScrollViewer?.Viewport.Height ?? 0;
        var loaded = _windowEnd - _windowStart;
        _dbgStats.Text =
            $"off:    {off,9:F1}px\n" +
            $"extent: {ext,9:F1}px\n" +
            $"vp:     {vp,9:F1}px\n" +
            $"vel:    {_dbgLastVelocity,7:F0}px/s {(_dbgLastVelocity >= ScrollVelocityThreshold ? "FAST" : "    ")}\n" +
            $"window: ch{_windowStart + 1}..ch{_windowEnd} ({loaded} loaded)";
    }

    /// <summary>
    /// Estimates chapter height from verse count × average line height.
    /// Used for scroll offset compensation when the chapter is not yet realized.
    /// ~60px per paragraph is a conservative estimate.
    /// </summary>
    private double EstimateChapterHeight(int chapter)
    {
        // chapter is 1-based; _chapterGroups is 0-based.
        var groupIdx = chapter - 1;
        if (groupIdx < 0 || groupIdx >= _chapterGroups.Count) return 600;
        var paragraphCount = _chapterGroups[groupIdx].Count;
        return paragraphCount * 60;    // 60 px per paragraph
    }

    /// <summary>
    /// Returns the actual measured height of a chapter by summing realized ListBoxItem heights.
    /// Returns null if the chapter is not currently realized.
    /// </summary>
    private double? MeasureChapterHeight(int chapter)
    {
        if (_paragraphList == null) return null;

        double total = 0;
        bool found = false;

        foreach (var item in _paragraphList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (item.DataContext is not BibleParagraph para) continue;
            // See MeasureWindowChapterHeights: _paragraphChapterInfo can't match the
            // PrepareForDisplay copies that are actually in the ListBox. StartChapter is what
            // ChapterGroupBuilder derives Chapter from anyway.
            if (para.StartChapter != chapter) continue;
            total += item.Bounds.Height;
            found = true;
        }

        return found ? total : null;
    }

    private void CheckWindowBounds()
    {
        if (_isAdjustingWindow) return;
        if (_paragraphScrollViewer == null || _chapterGroups.Count == 0) return;
        // Single-chapter mode: the window is pinned to exactly one chapter (see
        // EnsureChapterInWindow/ReinitializeWindow) and must never extend/trim across
        // chapter boundaries — that's the whole point of disabling infinite scroll.
        if (IsInfiniteScrollDisabled) return;
        // Trims are never urgent, and extends here are the non-precise path — both can wait
        // for the coast to finish. See ShouldDeferWindowWorkForCoast.
        if (ShouldDeferWindowWorkForCoast()) return;

        // Don't make trimming/extending decisions when the viewport has not been
        // measured yet — vpHeight == 0 makes every condition evaluate incorrectly
        // (e.g. "contentBottom > 0" looks like "trim" when we should do nothing).
        var vpHeight = _paragraphScrollViewer.Viewport.Height;
        if (vpHeight <= 0) return;

        _isAdjustingWindow = true;
        try
        {
            var scrollTop     = _paragraphScrollViewer.Offset.Y;
            var scrollBottom  = scrollTop + vpHeight;
            var contentBottom = _paragraphScrollViewer.Extent.Height;

            // Extend up FIRST — if it fires, bottom operations below are deferred to avoid
            // contaminating the extent snapshot set by ExtendWindowUp.
            if (_windowStart > 0 && scrollTop < vpHeight * 0.5)
            {
                ExtendWindowUp();
            }

            // Extend down: skip when top-extent compensation is pending (would inflate actualAdded).
            if (!IsUpExtendPending &&
                _windowEnd < _chapterGroups.Count && contentBottom - scrollBottom < vpHeight)
            {
                ExtendWindowDown(vpHeight * 3);
            }

            // Trims themselves only run once the scroll is genuinely idle — not just settled
            // for 100ms, but not still being actively dragged/panned (a brief pause mid-gesture
            // shouldn't trigger a trim's layout pass and stutter the gesture). Coasting is
            // already excluded above by ShouldDeferWindowWorkForCoast; this catches the
            // finger/mouse-still-down case that check doesn't cover. See OnListBoxMouseReleased
            // / OnMarginTouchReleased, which re-arm this check on release so a deferred trim
            // isn't stranded when release produces no further ScrollChanged event.
            var isActivelyDraggingOrPanning = _isMouseDragging || _isTouchPanning;

            // Trim top: mutually exclusive with the ExtendWindowUp condition above, but guard for safety.
            if (!isActivelyDraggingOrPanning && !IsUpExtendPending && _windowEnd - _windowStart > 1 && scrollTop > vpHeight * _trimThresholdMultiplier)
            {
                bool safeToTrimTop = false;
                if (_chapterStartY.Count > 0)
                {
                    var (topVisible, _) = GetVisibleChapterRange(scrollTop, scrollBottom);
                    safeToTrimTop = (_windowStart + 1) < (topVisible - 1);
                }
                if (safeToTrimTop)
                    TrimWindowTop();
            }

            // Trim bottom: could contaminate extent snapshot if ExtendWindowUp also fired this pass.
            if (!isActivelyDraggingOrPanning && !IsUpExtendPending && _windowEnd - _windowStart > 1 && contentBottom - scrollBottom > vpHeight * _trimThresholdMultiplier)
            {
                bool safeToTrimBottom = false;
                if (_chapterStartY.Count > 0)
                {
                    var (_, bottomVisible) = GetVisibleChapterRange(scrollTop, scrollBottom);
                    safeToTrimBottom = _windowEnd > (bottomVisible + 1);
                }
                if (safeToTrimBottom)
                    TrimWindowBottom();
            }
        }
        finally
        {
            _isAdjustingWindow = false;
        }

        // CheckWindowBounds only runs once ~100ms after the last scroll event settles (its
        // caller re-debounces on every ScrollChanged), so reaching here already means the user
        // has genuinely paused — no separate idle-detection timer needed.
        TryStartIdlePreload();
    }

    /// <summary>
    /// Starts (if not already running) a small self-rescheduling timer that preloads
    /// neighbouring chapters one at a time while the user is idle — not actively touch-panning,
    /// mouse-dragging, or coasting on inertia. Each tick re-checks those flags before doing any
    /// work, so if the user resumes interacting, preloading stops before the next chapter loads
    /// rather than mid-chapter; there is no cost paid while actively scrolling.
    /// </summary>
    private void TryStartIdlePreload()
    {
        if (_isTouchPanning || _isMouseDragging || IsFlinging) return;
        if (_idlePreloadTimer?.IsEnabled == true) return;

        _idlePreloadTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _idlePreloadTimer.Tick -= OnIdlePreloadTimerTick; // guard against double-subscribe
        _idlePreloadTimer.Tick += OnIdlePreloadTimerTick;
        _idlePreloadTimer.Start();
    }

    private void OnIdlePreloadTimerTick(object? sender, EventArgs e)
    {
        if (_isTouchPanning || _isMouseDragging || IsFlinging || _isAdjustingWindow)
        {
            _idlePreloadTimer!.Stop();
            return;
        }

        if (_paragraphScrollViewer == null || _chapterGroups.Count == 0)
        {
            _idlePreloadTimer!.Stop();
            return;
        }

        var vpHeight = _paragraphScrollViewer.Viewport.Height;
        if (vpHeight <= 0)
        {
            _idlePreloadTimer!.Stop();
            return;
        }

        var target = vpHeight * _idlePreloadTargetMultiplier;
        var didWork = false;

        _isAdjustingWindow = true;
        try
        {
            var scrollTop     = _paragraphScrollViewer.Offset.Y;
            var scrollBottom  = scrollTop + vpHeight;
            var contentBottom = _paragraphScrollViewer.Extent.Height;

            // One chapter per tick per side — ExtendWindowUp() always adds exactly one, and
            // ExtendWindowDown(1) adds exactly one too (its loop stops once any chapter's
            // height clears the tiny 1px target). Re-evaluated every tick so both sides
            // gradually converge on the target without ever loading more than one chapter's
            // worth of work in a single frame.
            if (_windowStart > 0 && scrollTop < target)
            {
                ExtendWindowUp();
                didWork = true;
            }

            if (!IsUpExtendPending && _windowEnd < _chapterGroups.Count && contentBottom - scrollBottom < target)
            {
                ExtendWindowDown(1);
                didWork = true;
            }
        }
        finally
        {
            _isAdjustingWindow = false;
        }

        if (!didWork)
            _idlePreloadTimer!.Stop();
    }

    private bool _deferredWindowWorkDuringCoast;

    /// <summary>
    /// True while a momentum coast is running AND the viewport is still comfortably inside the
    /// realized content, meaning chapter loading can safely wait until the coast finishes.
    ///
    /// Why defer: each chapter add/remove costs a full layout pass measured at 150-720ms. That
    /// stalls the frames driving the fling, so the coast hitches (see FlingMaxStepMs: the fling
    /// clock pauses through a stall rather than jumping or aborting, but it is still a visible
    /// hitch). Deferring trades a slightly later load for a smooth coast.
    ///
    /// Unlike the old exponential coast (~260-390px), a hard flick now travels thousands of px
    /// (see FlingPhysics), so a coast CAN outrun the realized window. That is what the
    /// near-edge escape below is for: once the viewport is within half a screen of the edge of
    /// realized content, loading proceeds mid-coast (accepting the hitch) because blank spacer
    /// is worse than a stutter.
    ///
    /// The urgency escape below deliberately uses Extent.Height - _bottomSpacerHeight rather
    /// than raw Extent.Height: the latter includes the virtual spacer, so it describes the whole
    /// book rather than what is actually realized.
    /// </summary>
    private bool ShouldDeferWindowWorkForCoast()
    {
        if (!IsFlinging) return false;
        if (_paragraphScrollViewer == null) return false;

        var vpHeight = _paragraphScrollViewer.Viewport.Height;
        if (vpHeight <= 0) return false;

        var scrollTop    = _paragraphScrollViewer.Offset.Y;
        var scrollBottom = scrollTop + vpHeight;
        var loadedTop    = _topSpacerHeight;
        var loadedBottom = _paragraphScrollViewer.Extent.Height - _bottomSpacerHeight;
        var margin       = vpHeight * 0.5;

        // Never defer when the viewport is closing on the edge of realized content — blank
        // spacer is worse than a stutter.
        var nearTopEdge    = _windowStart > 0 && scrollTop - loadedTop < margin;
        var nearBottomEdge = _windowEnd < _chapterGroups.Count && loadedBottom - scrollBottom < margin;
        if (nearTopEdge || nearBottomEdge) return false;

        _deferredWindowWorkDuringCoast = true;
        return true;
    }

    /// <summary>
    /// Immediate (no debounce) extend-only check.
    /// Ensures the chapter immediately before the topmost visible chapter and the
    /// chapter immediately after the bottommost visible chapter are both in the window.
    /// Called at Loaded priority on every scroll event — fast enough to stay ahead
    /// of momentum scrolling without triggering a layout-loop.
    /// </summary>
    private void CheckWindowExtend()
    {
        if (_isAdjustingWindow) return;
        if (_paragraphScrollViewer == null || _chapterGroups.Count == 0) return;
        // Single-chapter mode: never load an adjacent chapter into the window.
        if (IsInfiniteScrollDisabled) return;
        if (ShouldDeferWindowWorkForCoast()) return;

        var vpHeight = _paragraphScrollViewer.Viewport.Height;
        if (vpHeight <= 0) return;

        var scrollTop    = _paragraphScrollViewer.Offset.Y;
        var scrollBottom = scrollTop + vpHeight;
        var contentBottom = _paragraphScrollViewer.Extent.Height;

        _isAdjustingWindow = true;
        try
        {
            if (_chapterStartY.Count > 0)
            {
                // Precise path: use measured chapter Y positions to determine which
                // chapters are actually visible, then ensure ±1 chapter is loaded.
                var (topVisible, bottomVisible) = GetVisibleChapterRange(scrollTop, scrollBottom);

                // Extend up: load the chapter before the topmost visible chapter.
                var needAbove = topVisible - 1;          // 1-based
                if (needAbove >= 1 && (needAbove - 1) < _windowStart)
                {
                    ExtendWindowUp();
                }

                // Extend down: load the chapter after the bottommost visible chapter.
                // Skip when a top-extend compensation is pending — both would run before the same
                // LayoutUpdated, inflating the actualAdded extent delta and overcorrecting offset.
                var needBelow = bottomVisible + 1;       // 1-based
                if (!IsUpExtendPending && needBelow <= _chapterGroups.Count && (needBelow - 1) >= _windowEnd)
                {
                    ExtendWindowDown(1);                 // targetHeight=1 → adds exactly one chapter
                }
            }
            else
            {
                // Fallback when chapter positions aren't measured yet: use content-height
                // heuristic (same logic as CheckWindowBounds extend conditions).
                if (_windowStart > 0 && scrollTop < vpHeight * 0.5)
                {
                    ExtendWindowUp();
                }
                if (!IsUpExtendPending && _windowEnd < _chapterGroups.Count && contentBottom - scrollBottom < vpHeight)
                {
                    ExtendWindowDown(vpHeight * 3);
                }
            }
        }
        finally
        {
            _isAdjustingWindow = false;
        }
    }

    /// <summary>
    /// Returns the 1-based chapter numbers of the topmost and bottommost chapters
    /// that overlap the visible scroll range, using the cached <see cref="_chapterStartY"/> positions.
    /// Falls back to virtual height estimates for chapters outside the loaded window.
    /// </summary>
    private (int TopChapter, int BottomChapter) GetVisibleChapterRange(double scrollTop, double scrollBottom)
    {
        // Start conservative: assume the entire loaded window might be visible.
        int topVisible    = _windowStart + 1;   // 1-based
        int bottomVisible = _windowStart + 1;   // 1-based

        foreach (var (chapter, chapterY) in _chapterStartY)
        {
            // Only consider chapters inside the loaded window.
            if (chapter < _windowStart + 1 || chapter > _windowEnd) continue;

            // topVisible = the highest-numbered chapter whose top edge is at or above scrollTop
            // (i.e. this chapter's content starts before or at the viewport top).
            if (chapterY <= scrollTop)
                topVisible = Math.Max(topVisible, chapter);

            // bottomVisible = the highest-numbered chapter whose top edge is at or above scrollBottom
            // (i.e. this chapter extends into or past the viewport bottom).
            if (chapterY <= scrollBottom)
                bottomVisible = Math.Max(bottomVisible, chapter);
        }

        // Extend into the bottom virtual spacer: when user has scrolled past the loaded window,
        // use virtual height estimates to find the target chapter.
        if (_paragraphScrollViewer != null && _windowEnd < _chapterGroups.Count && _virtualHeights.Length > 0)
        {
            var loadedContentBottom = _paragraphScrollViewer.Extent.Height - _bottomSpacerHeight;
            if (scrollBottom > loadedContentBottom)
            {
                var distanceIntoSpacer = scrollBottom - loadedContentBottom;
                var offset = FindVirtualChapter(_windowEnd, distanceIntoSpacer);
                bottomVisible = Math.Min(_chapterGroups.Count, _windowEnd + offset + 1);
            }
        }

        // Extend into the top virtual spacer: when user has scrolled above the loaded window.
        if (_windowStart > 0 && _virtualHeights.Length > 0 && scrollTop < _topSpacerHeight)
        {
            var distanceFromBottom = _topSpacerHeight - scrollTop;
            var offset = FindVirtualChapterFromEnd(_windowStart - 1, distanceFromBottom);
            topVisible = Math.Max(1, _windowStart - offset);
        }

        bottomVisible = Math.Max(topVisible, bottomVisible);
        return (topVisible, bottomVisible);
    }

    /// <summary>
    /// Finds how many chapters past <paramref name="startIdx"/> (0-based) the given
    /// <paramref name="targetOffset"/> falls, using virtual height estimates.
    /// </summary>
    private int FindVirtualChapter(int startIdx, double targetOffset)
    {
        double accumulated = 0;
        for (var i = startIdx; i < _virtualHeights.Length; i++)
        {
            accumulated += _virtualHeights[i];
            if (accumulated > targetOffset) return i - startIdx;
        }
        return _virtualHeights.Length - 1 - startIdx;
    }

    /// <summary>
    /// Finds how many chapters before <paramref name="endIdx"/> (0-based, inclusive)
    /// the given <paramref name="targetOffset"/> falls, scanning backwards.
    /// </summary>
    private int FindVirtualChapterFromEnd(int endIdx, double targetOffset)
    {
        double accumulated = 0;
        for (var i = endIdx; i >= 0; i--)
        {
            accumulated += _virtualHeights[i];
            if (accumulated > targetOffset) return endIdx - i;
        }
        return endIdx;
    }

    private void EnsureChapterInWindow(int chapter)
    {
        if (chapter < 1 || chapter > _chapterFirstIndex.Length) return;
        EnsureParagraphInWindow(_chapterFirstIndex[chapter - 1], 0);
    }

    /// <summary>Whether everything on screen around a paragraph at that height is already built.</summary>
    private bool IsLoadedFor(int paragraphIndex, double screenFraction)
    {
        var groupIdx = _paragraphs[paragraphIndex].StartChapter - 1;
        if (groupIdx < 0 || groupIdx >= _chapterGroups.Count) return false;
        if (IsInfiniteScrollDisabled) return _windowStart == groupIdx && _windowEnd == groupIdx + 1;

        var (start, end) = JumpChapters(groupIdx, paragraphIndex, screenFraction);
        return start >= _windowStart && end <= _windowEnd;
    }

    private (int Start, int End) JumpChapters(int groupIdx, int paragraphIndex, double screenFraction)
    {
        var viewport = _paragraphScrollViewer?.Viewport.Height ?? 0;
        return JumpWindow.Chapters(
            _chapterGroups.Select(g => g.Count).ToList(),
            groupIdx,
            paragraphIndex - _chapterFirstIndex[groupIdx],
            screenFraction,
            viewport > 0 ? viewport : 800);
    }

    /// <summary>
    /// Synchronously loads whole chapters so that the screen can be filled with the paragraph
    /// <paramref name="screenFraction"/> of the way down it. Called before positioning on a jump target. Only those
    /// chapters are built; the neighbours follow through the scroll-driven checks.
    /// </summary>
    private void EnsureParagraphInWindow(int paragraphIndex, double screenFraction)
    {
        if (paragraphIndex < 0 || paragraphIndex >= _paragraphs.Count) return;
        var chapter = _paragraphs[paragraphIndex].StartChapter;
        var groupIdx = chapter - 1;
        if (groupIdx < 0 || groupIdx >= _chapterGroups.Count) return;

        if (IsInfiniteScrollDisabled)
        {
            // "Already showing" here requires an exact single-chapter window with zero
            // spacers — the looser [start,end) containment check below isn't enough,
            // since a stale multi-chapter window (e.g. left over from before the toggle
            // was flipped) can contain groupIdx without actually being this chapter alone.
            if (_windowStart == groupIdx && _windowEnd == groupIdx + 1 &&
                _topSpacerHeight == 0 && _bottomSpacerHeight == 0)
                return;

            _isAdjustingWindow = true;
            ClearPendingUpExtend();
            _topCacheDirty = true;
            try
            {
                for (var i = _windowStart; i < _windowEnd; i++)
                    ChapterExitedWindow?.Invoke(this, i + 1);   // 1-based

                _windowedItems.Clear();
                _chapterStartY.Clear();
                _chapterLocalTops.Clear();
                _windowStart = 0;
                _windowEnd = 0;

                SetSingleChapterWindow(chapter);

                if (_paragraphScrollViewer != null)
                    _paragraphScrollViewer.Offset = new Vector(0, 0);
            }
            finally
            {
                _isAdjustingWindow = false;
            }
            return;
        }

        var (start, end) = JumpChapters(groupIdx, paragraphIndex, screenFraction);
        if (start >= _windowStart && end <= _windowEnd) return;

        // Only more below is wanted: add it and leave what is on screen alone.
        if (groupIdx >= _windowStart && groupIdx < _windowEnd && start >= _windowStart)
        {
            _isAdjustingWindow = true;
            try
            {
                while (_windowEnd < end)
                    ExtendWindowDown(1); // one chapter per call
            }
            finally
            {
                _isAdjustingWindow = false;
            }
            return;
        }

        _isAdjustingWindow = true;
        ClearPendingUpExtend();
        _topCacheDirty = true;
        try
        {
            // Evict loaded chapters so AppShellView removes their strokes before
            // the window is rebuilt. Same race as ReinitializeWindow: without exit
            // events, stale strokes stay in _cachedStrokes and render at wrong
            // positions in the new coordinate system while _chapterStartY is empty.
            for (var i = _windowStart; i < _windowEnd; i++)
            {
                ChapterExitedWindow?.Invoke(this, i + 1);   // 1-based
                _scrollMinimap?.FlashChapter(i + 1, entered: false);
            }

            // Rebuild the window around the target.
            _windowedItems.Clear();
            _chapterStartY.Clear();
            _chapterLocalTops.Clear();

            _windowStart = start;
            _windowEnd   = start;

            while (_windowEnd < end)
            {
                var ch = _windowEnd + 1;
                _windowedItems.AddRange(_chapterGroups[_windowEnd].Select(PrepareForDisplay));
                _windowEnd++;
                ChapterEnteredWindow?.Invoke(this, ch);
                _scrollMinimap?.FlashChapter(ch, entered: true);
            }

            // Recalculate spacer heights for the new window position.
            if (_virtualHeights.Length > 0)
            {
                _topSpacerHeight = _virtualHeights[.._windowStart].Sum();
                _bottomSpacerHeight = _virtualHeights[_windowEnd..].Sum();
                UpdateSpacers();
            }

            // Position viewport at the start of loaded content so text is visible immediately.
            // TopPadding may be large (virtual spacer for preceding chapters), so Offset.Y = 0
            // would show empty spacer. Jump to _topSpacerHeight to land on actual content.
            // Lay out first: until then the extent is the old window's, and the offset gets clamped to it. A clamped
            // offset sits in the blank spacer, and the scroll checks then load chapter after chapter to fill it.
            _paragraphList?.UpdateLayout();
            if (_paragraphScrollViewer != null)
                _paragraphScrollViewer.Offset = new Vector(0, _topSpacerHeight);
        }
        finally
        {
            _isAdjustingWindow = false;
        }
    }

    /// <summary>Adds stokes for chapters entering the window (with legacy anchor migration).</summary>
    public void AppendChapterStrokes(IReadOnlyList<JournalInkStroke> strokes)
    {
        var migrated = InkAnchorMigrator.Migrate(strokes, _paragraphChapterInfo, _paragraphs);
        _inkOverlay?.AppendChapterStrokes(migrated);
        UpdateDesktopJournalInkAreaWidth();
    }

    /// <summary>Removes strokes for a chapter leaving the window.</summary>
    public void RemoveChapterStrokes(int chapter) =>
        _inkOverlay?.RemoveChapterStrokes(chapter);

    /// <summary>Atomically replaces strokes for one chapter (with legacy anchor migration). No global clear.</summary>
    public void ReplaceChapterStrokes(int chapter, IReadOnlyList<JournalInkStroke> strokes)
    {
        var migrated = InkAnchorMigrator.Migrate(strokes, _paragraphChapterInfo, _paragraphs, _activeLayoutEngineVersion);
        _inkOverlay?.ReplaceChapterStrokes(chapter, migrated);
        UpdateDesktopJournalInkAreaWidth();
    }

    private IReadOnlyList<JournalInkStroke> MigrateStrokeAnchors(IReadOnlyList<JournalInkStroke> strokes) =>
        InkAnchorMigrator.Migrate(strokes, _paragraphChapterInfo, _paragraphs, _activeLayoutEngineVersion);

    // ── Ink paragraph anchoring helpers ───────────────────────────────────────

    /// <summary>
    /// Maps each paragraph instance currently in <see cref="_windowedItems"/> to its
    /// (1-based chapter, within-chapter index), keyed by REFERENCE.
    ///
    /// _paragraphChapterInfo cannot be used against realized ListBoxItems: it uses default
    /// (structural) record equality and is keyed by the original paragraphs, but every
    /// ListBoxItem's DataContext is the PrepareForDisplay copy, which differs in
    /// EffectivePoetryLevel for poetry — so those lookups silently skipped the large majority
    /// of rows in a poetry-heavy book like Psalms. Walking _windowedItems gives us the exact
    /// instances the containers hold. Window mutations always add/remove whole chapters, so
    /// position-within-chapter here matches ChapterGroupBuilder's LocalIndex by construction.
    /// </summary>
    private Dictionary<BibleParagraph, (int Chapter, int LocalIndex)> BuildWindowedParagraphInfo()
    {
        var info = new Dictionary<BibleParagraph, (int Chapter, int LocalIndex)>(
            _windowedItems.Count, ReferenceEqualityComparer.Instance);

        var chapter = -1;
        var localIndex = 0;
        foreach (var para in _windowedItems)
        {
            if (para.StartChapter != chapter)
            {
                chapter = para.StartChapter;
                localIndex = 0;
            }
            info[para] = (chapter, localIndex++);
        }

        return info;
    }

    /// <summary>
    /// Walks the visual tree once and caches every paragraph's content-space Y.
    /// Called after layout settles; safe to call repeatedly (cheap if no change).
    /// </summary>
    private void RebuildParagraphTopCache()
    {
        if (_paragraphList == null || _paragraphScrollViewer == null)
            return;

        var windowedInfo = BuildWindowedParagraphInfo();
        var byChapter = new Dictionary<int, List<(int LocalIndex, double ViewportY)>>();

        foreach (var item in _paragraphList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (item.DataContext is not BibleParagraph para) continue;
            if (!windowedInfo.TryGetValue(para, out var info)) continue;

            var viewportY = item.TranslatePoint(default, _paragraphScrollViewer)?.Y;
            if (viewportY == null) continue;

            if (!byChapter.TryGetValue(info.Chapter, out var list))
            {
                list = [];
                byChapter[info.Chapter] = list;
            }
            list.Add((info.LocalIndex, viewportY.Value));
        }

        var scrollY = _paragraphScrollViewer.Offset.Y;

        foreach (var (chapter, items) in byChapter)
        {
            items.Sort((a, b) => a.LocalIndex.CompareTo(b.LocalIndex));
            var chapterViewportTop = items.Count > 0 ? items[0].ViewportY : 0;
            _chapterStartY[chapter] = scrollY + chapterViewportTop;

            var maxLocalIndex = items.Count > 0 ? items[^1].LocalIndex : 0;
            var localTops = new double[maxLocalIndex + 1];
            Array.Fill(localTops, -1.0);
            foreach (var (localIndex, viewportY) in items)
                localTops[localIndex] = viewportY - chapterViewportTop;

            _chapterLocalTops[chapter] = localTops;
        }
    }

    /// <summary>O(1) paragraph content-top lookup for the ink drift-correction callback.</summary>
    private double? GetParagraphContentTopFast(int chapter, int withinChapterIndex)
    {
        if (!_chapterStartY.TryGetValue(chapter, out var chapterY)) return null;
        if (!_chapterLocalTops.TryGetValue(chapter, out var localTops)) return null;
        if (withinChapterIndex < 0 || withinChapterIndex >= localTops.Length) return null;
        var local = localTops[withinChapterIndex];
        return local >= 0 ? chapterY + local : null;
    }

    private (int Chapter, int LocalIndex, double ContentTop)? FindParagraphAtContentY(double contentY)
    {
        if (_paragraphList == null || _paragraphScrollViewer == null || _paragraphs.Count == 0)
            return null;

        var scrollY = _paragraphScrollViewer.Offset.Y;
        var windowedInfo = BuildWindowedParagraphInfo();   // see BuildWindowedParagraphInfo: _paragraphChapterInfo can't match display copies
        (int Chapter, int LocalIndex, double ContentTop, double Height)? best = null;
        double bestDist = double.MaxValue;

        foreach (var item in _paragraphList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (item.DataContext is not BibleParagraph para) continue;
            if (!windowedInfo.TryGetValue(para, out var info)) continue;

            var top = item.TranslatePoint(default, _paragraphScrollViewer)?.Y;
            if (top == null) continue;

            var contentTop = scrollY + top.Value;
            var height = item.Bounds.Height;

            if (contentY >= contentTop && contentY <= contentTop + height)
                return (info.Chapter, info.LocalIndex, contentTop);

            var dist = Math.Min(Math.Abs(contentY - contentTop),
                                Math.Abs(contentY - (contentTop + height)));
            if (dist < bestDist)
            {
                bestDist = dist;
                best = (info.Chapter, info.LocalIndex, contentTop, height);
            }
        }

        return best.HasValue ? (best.Value.Chapter, best.Value.LocalIndex, best.Value.ContentTop) : null;
    }

    /// <summary>
    /// Given a paragraph index, returns its current content-space top if
    /// the paragraph is currently realized in the visual tree.
    /// </summary>
    private double? GetParagraphContentTopByIndex(int paragraphIndex)
    {
        if (_paragraphList == null || _paragraphScrollViewer == null ||
            paragraphIndex < 0 || paragraphIndex >= _paragraphs.Count)
            return null;

        var targetPara = _paragraphs[paragraphIndex];

        foreach (var item in _paragraphList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (!ReferenceEquals(item.DataContext, targetPara)) continue;
            var top = item.TranslatePoint(default, _paragraphScrollViewer)?.Y;
            if (top == null) continue;
            return _paragraphScrollViewer.Offset.Y + top.Value;
        }

        return null;
    }


    // ── Settings flyout handlers ─────────────────────────────────────────────

    // ── Chapter navigation toolbar ────────────────────────────────────────────

    private async void OnPrevChapterClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ScriptureViewModel vm) return;
        vm.GoToPreviousChapter();
        vm.Header = $"{vm.BookTitle} {vm.SelectedLookupChapter}:{vm.SelectedLookupVerse}";
        _suppressReaderProgressSync = true;
        try { await ScrollToReferenceAsync(vm.SelectedLookupChapter, 1); }
        finally { _suppressReaderProgressSync = false; }
    }

    private async void OnNextChapterClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ScriptureViewModel vm) return;
        vm.GoToNextChapter();
        vm.Header = $"{vm.BookTitle} {vm.SelectedLookupChapter}:{vm.SelectedLookupVerse}";
        _suppressReaderProgressSync = true;
        try { await ScrollToReferenceAsync(vm.SelectedLookupChapter, 1); }
        finally { _suppressReaderProgressSync = false; }
    }

    // ── Theme swatches ──────────────────────────────────────────────────────

    private static readonly Color SelectedOutlineColor = Color.Parse("#0078D7");

    private void BuildThemeSwatches()
    {
        if (_themeSwatchPanel == null) return;
        _themeSwatchPanel.Children.Clear();

        foreach (var theme in Models.AppTheme.All)
        {
            var btn = new Button
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(0),
                Tag = theme.Id,
                Background = new SolidColorBrush(theme.SwatchColor),
                BorderThickness = new Thickness(theme.SwatchColor == Colors.White ? 1 : 2),
            };
            Avalonia.Controls.ToolTip.SetTip(btn, theme.Label);

            btn.Click += OnThemeSwatchClick;
            _themeSwatchPanel.Children.Add(btn);
        }

        UpdateThemeSwatchSelection();
    }

    private void UpdateThemeSwatchSelection()
    {
        if (_themeSwatchPanel == null) return;
        var selected = (DataContext as ScriptureViewModel)?.AppVM.SelectedThemeId
                       ?? Models.AppTheme.LightWhite.Id;

        foreach (var button in _themeSwatchPanel.Children.OfType<Button>())
        {
            var theme = Models.AppTheme.GetById(button.Tag as string);
            button.BorderBrush = new SolidColorBrush((button.Tag as string) == selected
                ? SelectedOutlineColor
                : Color.Parse(theme.SwatchColor == Colors.White ? "#CCCCCC" : "#00000000"));
        }
    }

    private void OnThemeSwatchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string themeId) return;
        if (DataContext is not ScriptureViewModel vm) return;

        vm.AppVM.SelectedThemeId = themeId;
        var theme = Models.AppTheme.GetById(themeId);
        ApplyTheme(theme);

        // If the flyout is currently open, force the FlyoutPresenter background to update
        // immediately — DynamicResource propagation from a theme-variant change doesn't
        // reach the PopupRoot's presenter while it's open.
        // if (_appMenuButton?.Flyout is Flyout { IsOpen: true } openFlyout)
        // {
        //     var newBg = new SolidColorBrush(theme.BackgroundOverride ?? theme.SwatchColor);
        //     if (openFlyout.Content is Visual contentRoot)
        //     {
        //         Visual? node = contentRoot;
        //         while (node != null)
        //         {
        //             if (node is FlyoutPresenter presenter)
        //             {
        //                 presenter.Background = newBg;
        //                 break;
        //             }
        //             node = node.VisualParent;
        //         }
        //     }
        // }

        UpdateThemeSwatchSelection();
    }

    // ── Reading font buttons ─────────────────────────────────────────────────

    private void BuildReadingFontButtons()
    {
        if (_readingFontPanel == null) return;
        _readingFontPanel.Children.Clear();

        foreach (var font in ReadingFont.All)
        {
            var btn = new Button
            {
                Content = font.Label,
                FontFamily = font.Family,
                FontSize = 15,
                Tag = font.Id,
                Height = 36, // the faces have different line heights
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(4, 0),
                BorderThickness = new Thickness(2),
            };
            btn.Click += OnReadingFontClick;
            _readingFontPanel.Children.Add(btn);
        }
    }

    private void OnReadingFontClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string fontId } && DataContext is ScriptureViewModel vm)
            vm.AppVM.SelectedReadingFontId = fontId;
    }

    // Outlines the reader's choice, which a journal's own font does not change.
    private void UpdateReadingFontSelection()
    {
        if (_readingFontPanel == null) return;
        var selected = (DataContext as ScriptureViewModel)?.AppVM.SelectedReadingFont.Id ?? ReadingFont.Default.Id;
        foreach (var button in _readingFontPanel.Children.OfType<Button>())
            button.BorderBrush = (button.Tag as string) == selected
                ? new SolidColorBrush(SelectedOutlineColor)
                : Brushes.Transparent;
    }

    // ── Text size and line spacing buttons ───────────────────────────────────

    private void OnTextSmallerClick(object? sender, RoutedEventArgs e) => StepTextSize(-1);
    private void OnTextLargerClick(object? sender, RoutedEventArgs e) => StepTextSize(1);
    private void OnSpacingTighterClick(object? sender, RoutedEventArgs e) => StepLineSpacing(-1);
    private void OnSpacingLooserClick(object? sender, RoutedEventArgs e) => StepLineSpacing(1);

    private void StepTextSize(int by)
    {
        if (DataContext is ScriptureViewModel vm)
            vm.AppVM.ReadingFontSize = ReadingTextSize.Step(ReadingTextSize.Sizes, vm.AppVM.ReadingFontSize, by);
    }

    private void StepLineSpacing(int by)
    {
        if (DataContext is ScriptureViewModel vm)
            vm.AppVM.ReadingLineSpacing =
                ReadingTextSize.Step(ReadingTextSize.Spacings, vm.AppVM.ReadingLineSpacing, by);
    }

    private void OnReadingSizeResetClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ScriptureViewModel vm)
            (vm.AppVM.ReadingFontSize, vm.AppVM.ReadingLineSpacing) = ResetSizeAndSpacing();
    }

    // What Reset goes back to: the app's defaults, or with a journal open, what that journal is set in.
    private (double Size, double Spacing) ResetSizeAndSpacing()
    {
        if (!_journalActive || _paragraphList == null)
            return (ReadingTextSize.DefaultSize, ReadingTextSize.DefaultSpacing);

        var size = _paragraphList.GetValue(ScriptureTextBlock.ReadingSizeProperty);
        var lineHeight = _paragraphList.GetValue(ScriptureTextBlock.ReadingLineHeightProperty);
        return (ReadingTextSize.Nearest(ReadingTextSize.Sizes, size),
            ReadingTextSize.Nearest(ReadingTextSize.Spacings, lineHeight / size));
    }

    // Shows the reader's choice, and greys the buttons that would not change it.
    private void UpdateReadingSizeControls()
    {
        if (DataContext is not ScriptureViewModel vm) return;

        var (size, spacing) = (vm.AppVM.ReadingFontSize, vm.AppVM.ReadingLineSpacing);
        if (_textSizeValue != null) _textSizeValue.Text = size.ToString(CultureInfo.InvariantCulture);
        if (_lineSpacingValue != null) _lineSpacingValue.Text = spacing.ToString("0.0#", CultureInfo.InvariantCulture);
        if (_textSmallerButton != null) _textSmallerButton.IsEnabled = size > ReadingTextSize.Sizes[0];
        if (_textLargerButton != null) _textLargerButton.IsEnabled = size < ReadingTextSize.Sizes[^1];
        if (_spacingTighterButton != null) _spacingTighterButton.IsEnabled = spacing > ReadingTextSize.Spacings[0];
        if (_spacingLooserButton != null) _spacingLooserButton.IsEnabled = spacing < ReadingTextSize.Spacings[^1];
        if (_readingSizeResetButton != null)
            _readingSizeResetButton.IsEnabled = (size, spacing) != ResetSizeAndSpacing();
    }

    /// <summary>
    /// Ensures the checked translation RadioButton in the Settings flyout matches
    /// AppVM.ActiveTranslationId. Avalonia has no built-in "checked-by-value" radio binding, so
    /// this mirrors the same code-behind "recompute the selected UI state" approach already used
    /// for theme selection (see BuildThemeSwatches/OnThemeSwatchClick) rather than introducing a
    /// new converter. Safe to call whether or not the flyout/ItemsControl content has been
    /// realized yet — it simply finds nothing and is a no-op in that case.
    /// </summary>
    private void UpdateTranslationRadioSelection()
    {
        if (DataContext is not ScriptureViewModel vm) return;
        if (_appMenuButton?.Flyout is not Flyout { Content: Control flyoutContent }) return;

        var activeId = vm.AppVM.ActiveTranslationId;
        var match = flyoutContent.GetVisualDescendants()
            .OfType<RadioButton>()
            .FirstOrDefault(r => r.GroupName == "TranslationSelector" && (r.Tag as string) == activeId);
        if (match != null)
            match.IsChecked = true;
    }

    private async void OnTranslationRadioClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string translationId }) return;
        if (DataContext is not ScriptureViewModel vm) return;

        vm.AppVM.AppendSyncDebugLog($"[TranslationSwitch] Radio clicked: '{translationId}' (was '{vm.AppVM.ActiveTranslationId}'), current book '{vm.BookCode}' ch{vm.SelectedLookupChapter}:{vm.SelectedLookupVerse}.");

        // Await the persist before reloading — TryLoadBookFromApiAsync re-reads the active
        // translation from disk (TranslationManager.GetActiveTranslationIdAsync), so if the save
        // hasn't landed yet, the reload can race and pick up the previous translation's content.
        await vm.AppVM.SetActiveTranslationIdAsync(translationId);
        vm.AppVM.AppendSyncDebugLog($"[TranslationSwitch] Persisted active translation '{translationId}'. Reloading book…");

        var result = await vm.TryLoadBookFromApiAsync(vm.BookCode, vm.SelectedLookupChapter, vm.SelectedLookupVerse);
        if (!result.Success)
        {
            vm.Status = $"Could not load {vm.BookCode} from this translation: {result.Error}";
            vm.AppVM.AppendSyncDebugLog($"[TranslationSwitch] Reload FAILED: {result.Error}");
        }
        else
        {
            vm.AppVM.AppendSyncDebugLog($"[TranslationSwitch] Reload succeeded, {vm.Paragraphs.Count} paragraphs now in viewer.");
        }
    }

    private async void OnImportTranslationClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ScriptureViewModel vm) return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is not { } storageProvider) return;

        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Translation ZIP",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("ZIP archive") { Patterns = ["*.zip"] }]
        });

        if (files.Count == 0) return;

        var file = files[0];
        var displayName = Path.GetFileNameWithoutExtension(file.Name);
        var tempZipPath = Path.Combine(Path.GetTempPath(), $"import_{Guid.NewGuid():N}.zip");

        try
        {
            await using (var stream = await file.OpenReadAsync())
            await using (var fileStream = File.Create(tempZipPath))
                await stream.CopyToAsync(fileStream);

            var result = await vm.AppVM.PrepareTranslationImportAsync(tempZipPath, file.Name, displayName);
            if (!result.IsSuccess)
                vm.Status = $"Import failed: {result.ErrorMessage}";
            else if (!vm.AppVM.HasPendingImportWarning)
                vm.Status = $"Imported \"{displayName}\".";
        }
        catch (Exception ex)
        {
            vm.Status = $"Import failed: {ex.Message}";
        }
        finally
        {
            try { File.Delete(tempZipPath); } catch { /* best-effort cleanup */ }
        }
    }

    private async void OnConfirmImportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ScriptureViewModel vm) return;
        var result = await vm.AppVM.ConfirmPendingImportAsync();
        vm.Status = result.IsSuccess ? "Translation imported." : $"Failed to import: {result.ErrorMessage}";
    }

    private void OnCancelImportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ScriptureViewModel vm) return;
        vm.AppVM.CancelPendingImport();
    }

    private async void OnDeleteTranslationClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string translationId }) return;
        if (DataContext is not ScriptureViewModel vm) return;

        var result = await vm.AppVM.DeleteTranslationAsync(translationId);
        vm.Status = result.IsSuccess ? "Translation deleted." : $"Failed to delete: {result.ErrorMessage}";
    }

    private void OnRenameTranslationClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TranslationListItem item }) return;
        item.PendingName = item.DisplayName;
        item.IsRenaming = true;
    }

    private async void OnSaveRenameClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TranslationListItem item }) return;
        if (DataContext is not ScriptureViewModel vm) return;

        var newName = item.PendingName;
        var result = await vm.AppVM.RenameTranslationAsync(item.Id, newName);
        vm.Status = result.IsSuccess ? "Translation renamed." : $"Failed to rename: {result.ErrorMessage}";
        // On success, RenameTranslationAsync's RefreshTranslationsAsync rebuilds the whole
        // InstalledTranslations collection with fresh TranslationListItem instances (IsRenaming
        // defaults to false), so this item's editing state is discarded either way — no need to
        // explicitly reset IsRenaming here on the success path. On failure, reset explicitly:
        if (!result.IsSuccess)
            item.IsRenaming = false;
    }

    private void OnCancelRenameClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TranslationListItem item }) return;
        item.PendingName = item.DisplayName;
        item.IsRenaming = false;
    }

    /// <summary>Apply the given theme: set variant + resource overrides.</summary>
    public void ApplyTheme(Models.AppTheme theme)
    {
        _currentTheme = theme;
        if (Application.Current == null) return;
        Application.Current.RequestedThemeVariant = theme.Variant;

        // Always set ThemeBackgroundBrush so open DynamicResource bindings (e.g. Flyout PopupRoot)
        // update immediately — Application resource changes propagate; variant-fallback removal does not.
        Application.Current.Resources["ThemeBackgroundBrush"] =
            new SolidColorBrush(theme.BackgroundOverride ?? theme.SwatchColor);

        if (theme.ForegroundOverride is { } fg)
            Application.Current.Resources["ThemeForegroundBrush"] = new SolidColorBrush(fg);
        else
            Application.Current.Resources.Remove("ThemeForegroundBrush");

        Application.Current.Resources["ReadingMutedBrush"] = new SolidColorBrush(theme.MutedColor);
        Application.Current.Resources["ReadingLightBrush"] = new SolidColorBrush(theme.LightColor);
        Application.Current.Resources["ReadingRuleBrush"] = new SolidColorBrush(theme.RuleColor);

        var navBarColor = theme.BackgroundOverride ?? theme.SwatchColor;
        PlatformHelper.OnNavigationBarColorChanged?.Invoke(navBarColor);

        // The status bar matches the header bar, which takes its colour from the M3 surface-container
        // token for the theme's variant (looked up per variant: the app-level variant has only just changed).
        if (Application.Current.TryGetResource("M3SurfaceContainerBrush", theme.Variant, out var header) &&
            header is ISolidColorBrush headerBrush)
            PlatformHelper.SetStatusBarColor(headerBrush.Color);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_watchedAppVM != null)
        {
            _watchedAppVM.PropertyChanged -= OnAppVMPropertyChanged;
            _watchedAppVM.InstalledTranslations.CollectionChanged -= OnInstalledTranslationsCollectionChanged;
            _watchedAppVM = null;
        }
        if (DataContext is ScriptureViewModel vm)
        {
            _watchedAppVM = vm.AppVM;
            vm.AppVM.PropertyChanged += OnAppVMPropertyChanged;
            vm.AppVM.InstalledTranslations.CollectionChanged += OnInstalledTranslationsCollectionChanged;
        }
    }

    private void OnAppVMPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppViewModel.ActiveTranslationId))
            Dispatcher.UIThread.Post(UpdateTranslationRadioSelection, DispatcherPriority.Loaded);
        if (e.PropertyName == nameof(AppViewModel.IsInfiniteScrollEnabled))
            ApplyInfiniteScrollModeChanged();
        if (e.PropertyName == nameof(AppViewModel.SelectedReadingFont))
        {
            UpdateReadingFontSelection();
            OnReadingTextChanged();
        }
        if (e.PropertyName is nameof(AppViewModel.ReadingFontSize) or nameof(AppViewModel.ReadingLineSpacing))
        {
            UpdateReadingSizeControls();
            OnReadingTextChanged();
        }
    }

    // The reader's own choice of font, size and spacing. A journal keeps those it was drawn in.
    private void ApplyReadingText()
    {
        if (_paragraphList == null || _journalActive || DataContext is not ScriptureViewModel vm) return;

        _paragraphList.FontFamily = vm.AppVM.SelectedReadingFont.Family;
        SetReadingSize(vm.AppVM.ReadingFontSize, vm.AppVM.ReadingLineHeight);
    }

    // Read by the v5 paragraphs only: the older templates set their own sizes.
    private void SetReadingSize(double size, double lineHeight)
    {
        _paragraphList!.SetValue(ScriptureTextBlock.ReadingSizeProperty, size);
        _paragraphList.SetValue(ScriptureTextBlock.ReadingLineHeightProperty, lineHeight);
    }

    private void OnReadingTextChanged()
    {
        if (_paragraphList == null || _journalActive || DataContext is not ScriptureViewModel vm) return;

        // A change that comes before the last one has scrolled back returns to the same verse.
        var (chapter, verse) = _reflowTarget ?? (vm.SelectedLookupChapter, vm.SelectedLookupVerse);
        var shapeBefore = TextShape();

        // Laying the new text out scrolls the list: the header must not follow it off the verse being kept.
        var wasSuppressed = _suppressReaderProgressSync;
        _suppressReaderProgressSync = true;
        ApplyReadingText();
        var reflowed = TextShape() != shapeBefore;
        _suppressReaderProgressSync = wasSuppressed;

        ShowParagraphsForLayout(chapter, verse, keepPosition: true, reflowed);
    }

    // RefreshTranslationsAsync rebuilds InstalledTranslations with brand-new TranslationListItem
    // instances (see AppViewModel.RefreshTranslationsAsync), which replaces the ItemsControl's
    // generated RadioButtons — re-sync the checked state afterward so the active translation
    // stays visually selected across imports/deletes/renames of other rows while Settings is open.
    private void OnInstalledTranslationsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(UpdateTranslationRadioSelection, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Re-windows the currently displayed content when the infinite-scroll toggle
    /// flips, so the switch takes effect immediately without needing to change chapter.
    /// ReinitializeWindow() branches internally on the (now-updated) flag to rebuild
    /// either a single-chapter window or a normal buffered window starting at chapter 1;
    /// EnsureChapterInWindow() then moves that window to the chapter the user was on.
    /// </summary>
    private void ApplyInfiniteScrollModeChanged()
    {
        if (_paragraphList == null || _chapterGroups.Count == 0) return;
        var currentChapter = DataContext is ScriptureViewModel vm
            ? Math.Max(1, vm.SelectedLookupChapter)
            : _windowStart + 1;
        ReinitializeWindow();
        EnsureChapterInWindow(currentChapter);
        // The rail changes kind even if the new window leaves the scroll offset where it was.
        Dispatcher.UIThread.Post(RefreshReaderProgress, DispatcherPriority.Background);
    }

    private async void OnSyncAuthButtonClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ScriptureViewModel vm)
            await vm.AppVM.AuthenticateAsync();
    }

    private void OnSyncSignOutButtonClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ScriptureViewModel vm)
            vm.AppVM.SignOut();
    }

    private async void OnSyncForceSyncButtonClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ScriptureViewModel vm)
            await vm.AppVM.ForceSyncAsync();
    }

    // ── Standard handlers ────────────────────────────────────────────────────

    private void OnFootnoteButtonClick(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BibleFootnote footnote } button)
            ShowFootnote(footnote, button);
    }

    private void ShowFootnote(BibleFootnote footnote, Control anchor)
    {
        _footnoteTextBlock.Text = footnote.Text;
        _footnoteFlyout.ShowAt(anchor);
    }

    private void OnParagraphListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox listBox && listBox.SelectedIndex != -1)
            listBox.SelectedIndex = -1;
    }

    // ── Mouse drag scrolling ─────────────────────────────────────────────────

    private void OnListBoxMousePressed(object? sender, PointerPressedEventArgs e)
    {
        // Only handle mouse left or middle button for drag scrolling
        if (e.Pointer.Type != PointerType.Mouse) return;
        if (_inkOverlay?.AllowMouseInput == true) return;

        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed &&
            properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonPressed)
            return;

        // Don't intercept clicks on the scrollbar or other interactive controls
        if (e.Source is Visual sourceVisual &&
            (sourceVisual.FindAncestorOfType<ScrollBar>(includeSelf: true) != null ||
             sourceVisual.FindAncestorOfType<Button>(includeSelf: true) != null))
            return;

        _isMouseDragging = true;
        _lastMousePosition = e.GetPosition(this);
        e.Pointer.Capture(_paragraphList);
        e.Handled = true;
    }

    private void OnListBoxMouseMoved(object? sender, PointerEventArgs e)
    {
        if (!_isMouseDragging || _paragraphScrollViewer == null) return;
        if (e.Pointer.Type != PointerType.Mouse) return;

        var currentPosition = e.GetPosition(this);
        var deltaY = _lastMousePosition.Y - currentPosition.Y;

        // Apply scroll with smooth movement
        var newOffset = _paragraphScrollViewer.Offset.Y + deltaY;
        var maxY = Math.Max(0, _paragraphScrollViewer.Extent.Height - _paragraphScrollViewer.Viewport.Height);
        newOffset = Math.Clamp(newOffset, 0, maxY);

        _paragraphScrollViewer.Offset = new Vector(_paragraphScrollViewer.Offset.X, newOffset);
        _lastMousePosition = currentPosition;
        
        e.Handled = true;
    }

    private void OnListBoxMouseReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isMouseDragging || e.Pointer.Type != PointerType.Mouse) return;

        _isMouseDragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;

        // Catch up any trim that was deferred while dragging — a release with no further
        // movement produces no ScrollChanged event to re-arm the debounce on its own.
        ScheduleWindowBoundsCheck();
    }

    // ── Margin touch panning ─────────────────────────────────────────────────

    private void MarginLog(string msg)
    {
        if (ScrollTrace.Enabled) Trace($"touch {msg}");
        if (!EnableScrollDebugLogging) return;
        if (DataContext is ScriptureViewModel vm)
            Dispatcher.UIThread.Post(() => vm.AppVM.AppendSyncDebugLog($"[Margin] {msg}"));
    }

    // TEMP DIAGNOSTIC — read-only, no behavior change. Remove once the Android
    // portrait initial-centering bug is root-caused.
    private void HScrollDiagLog(string msg)
    {
        if (!EnableScrollDebugLogging) return;
        System.Diagnostics.Debug.WriteLine($"[HScrollDiag] {msg}");
        if (DataContext is ScriptureViewModel vm)
            Dispatcher.UIThread.Post(() => vm.AppVM.AppendSyncDebugLog($"[HScrollDiag] {msg}"));
    }

    // Only relevant while actively inking: a touch that lands close to where the pen was just
    // drawing/erasing is almost certainly the heel of the same hand, not a deliberate scroll.
    // A touch anywhere else — including a genuine single-finger scroll from the other hand — is
    // untouched by this check.
    private bool IsLikelyPalmContact(PointerPressedEventArgs e)
    {
        if (_annotationToggle?.IsChecked != true) return false;
        if (_inkOverlay == null || _inkAreaGrid == null) return false;

        var penPoint = _inkOverlay.LastPenViewportPoint;
        var penActivityUtc = _inkOverlay.LastPenActivityUtc;
        if (penPoint == null || penActivityUtc == null) return false;
        if (DateTime.UtcNow - penActivityUtc.Value > PalmRejectionGraceWindow) return false;

        var penPosInGrid = _inkOverlay.TranslatePoint(penPoint.Value, _inkAreaGrid) ?? penPoint.Value;
        var touchPos = e.GetPosition(_inkAreaGrid);
        var dx = touchPos.X - penPosInGrid.X;
        var dy = touchPos.Y - penPosInGrid.Y;
        return dx * dx + dy * dy <= PalmRejectionRadiusDip * PalmRejectionRadiusDip;
    }

    private void OnMarginTouchPressed(object? sender, PointerPressedEventArgs e)
    {
        MarginLog($"Pressed type={e.Pointer.Type} inkGrid={_inkAreaGrid != null} sv={_paragraphScrollViewer != null}");

        if (ScrollTrace.Enabled)
            Trace($"press id={e.Pointer.Id} type={e.Pointer.Type} y={_paragraphScrollViewer?.Offset.Y:F1} fling={(_fling != null ? "Y" : "n")} " +
                  $"pan={(_isTouchPanning ? "Y" : "n")} owner={_panPointerId?.ToString() ?? "-"} down=[{string.Join(",", _downTouchIds)}]");

        // Any pointer press stops the fling — mirrors native recognizer behavior.
        StopFling("press");

        if (e.Pointer.Type != PointerType.Touch) return;
        if (_inkAreaGrid == null) return;

        _downTouchIds.Add(e.Pointer.Id);

        if (IsLikelyPalmContact(e))
        {
            _rejectedPalmPointerId = e.Pointer.Id;
            _rejectedPalmStartPos = e.GetPosition(_inkAreaGrid);
            _rejectedPalmStartTicks = Environment.TickCount64;
            MarginLog($"REJECT palm: pointerId={e.Pointer.Id}");
            return;
        }

        // Don't intercept taps on the H-scroll lock FAB — it sits outside InkAreaGrid
        // but the tunnel handler fires for it too because it's in the right margin column.
        if (_hScrollLockButton != null && _hScrollLockButton.IsVisible)
        {
            var fabPt = e.GetPosition(_hScrollLockButton);
            if (fabPt.X >= 0 && fabPt.Y >= 0 &&
                fabPt.X <= _hScrollLockButton.Bounds.Width &&
                fabPt.Y <= _hScrollLockButton.Bounds.Height)
            {
                MarginLog("SKIP: FAB hit");
                return;
            }
        }

        // Scroll track touch — handle drag directly via tunnel so Android pointer
        // capture on the track itself (unreliable) is never needed.
        if (_scrollRail != null && _scrollRail.IsHitTestVisible)
        {
            var railPt = e.GetPosition(_scrollRail);
            if (_scrollRail.HitTest(railPt))
            {
                MarginLog("ACTIVATE scrollbar drag");
                _isTouchPanningScrollbar = true;
                BeginRailPress(railPt);
                ShowScrollRail();
                _touchVelocity.Reset();
                _touchVelocityX.Reset();
                e.Pointer.Capture(_inkAreaGrid);
                // The floating chapter bar paints over the rail's foot.
                var barTop = this.FindControl<Control>("FloatingToolbar")?.TranslatePoint(default, _scrollRail)?.Y;
                _scrollRail.HeldBottomInset = barTop is { } y ? Math.Max(0, _scrollRail.Bounds.Height - y + 4) : 0;
                _scrollRail.IsHeld = true;
                e.Handled = true;
                return;
            }
        }

        // A second contact while another finger is actively panning is never a new pan.
        if (_isTouchPanning && _panPointerId.HasValue && _panPointerId != e.Pointer.Id &&
            _downTouchIds.Contains(_panPointerId.Value) &&
            Environment.TickCount64 - _lastPanEventTicks < (long)PanOwnerStaleAfter.TotalMilliseconds)
        {
            MarginLog($"IGNORE extra contact pointerId={e.Pointer.Id} (pan owner={_panPointerId})");
            return;
        }

        var pos = e.GetPosition(_inkAreaGrid);
        var h = _inkAreaGrid.Bounds.Height;

        // Use the ListBox's actual bounds in InkAreaGrid coordinates.
        // When a journal layout sets MaxWidth, the ListBox is centered and its
        // Bounds.Left > 0, so the visual left margin is wider than the list's own padding.
        var listLeft  = _paragraphList?.Bounds.Left  ?? 0;
        var listRight = _paragraphList?.Bounds.Right ?? _inkAreaGrid.Bounds.Width;
        var textLeft  = listLeft  + (_paragraphList?.Padding.Left ?? 0);
        var textRight = listRight - (_rightMarginTouchZone?.Bounds.Width ?? 0);

        MarginLog($"pos=({pos.X:F0},{pos.Y:F0}) listL={listLeft:F0} listR={listRight:F0} textL={textLeft:F0} textR={textRight:F0}");

        // Also ignore touches above or below the InkAreaGrid (header row, etc.)
        if (pos.Y < 0 || pos.Y > h)
        {
            MarginLog("SKIP: outside grid Y");
            return;
        }

        MarginLog($"ACTIVATE pan id={e.Pointer.Id} inTextBody={pos.X >= textLeft && pos.X <= textRight}");
        StopFling("pan-start");
        BeginVelocityTracking(e);

        _isTouchPanning = true;
        _panPointerId = e.Pointer.Id;
        _lastPanEventTicks = Environment.TickCount64;
        _touchPanAxis = PanAxis.Undecided;
        _lastTouchPosition = GetStablePanPosition(e);
        _panStartPosition = _lastTouchPosition;
        _touchSettleUntilUtc = _annotationToggle?.IsChecked == true
            ? DateTime.UtcNow + AnnotationTouchSettleWindow
            : null;
        _touchSettleOrigin = _lastTouchPosition;

        // Capture immediately only on bare margin.
        // Text body and buttons (footnote chips sit in the right margin): defer capture to
        // OnMarginTouchMoved once movement is confirmed, so taps still reach their targets.
        bool inTextBody = pos.X >= textLeft && pos.X <= textRight;
        bool onButton = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) != null;
        if (!inTextBody && !onButton)
        {
            e.Pointer.Capture(_inkAreaGrid);
            e.Handled = true;
        }
    }

    private bool _loggedFirstMove;

    // _inkAreaGrid is itself the content horizontally scrolled by _contentHScrollContainer's
    // Offset, so measuring pan deltas via e.GetPosition(_inkAreaGrid) is self-referential: every
    // Offset write shifts _inkAreaGrid under the finger, making the next frame's measured
    // position reflect that shift and produce an equal-and-opposite delta -- an oscillation that
    // repeats every frame while panning (confirmed via real-device repro: offsetBefore on each
    // write exactly matched the previous write's newX, ping-ponging between two values). Measure
    // against _contentHScrollContainer instead -- its own Bounds don't move when its content
    // scrolls, so it's a stable reference frame for both axes (vertical scrolling of the nested
    // ListBox doesn't move it either).
    private Point GetStablePanPosition(PointerEventArgs e) =>
        _contentHScrollContainer != null ? e.GetPosition(_contentHScrollContainer) : e.GetPosition(_inkAreaGrid);

    // Promote a palm-rejected contact to a real pan if it moves like a deliberate flick.
    private bool TryPromoteRejectedContact(PointerEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch || _inkAreaGrid == null) return false;
        var elapsedMs = Environment.TickCount64 - _rejectedPalmStartTicks;
        if (elapsedMs > PalmPromoteWindowMs) return false;
        var pos = e.GetPosition(_inkAreaGrid);
        var dx = pos.X - _rejectedPalmStartPos.X;
        var dy = pos.Y - _rejectedPalmStartPos.Y;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < PalmPromoteMinDistanceDip) return false;
        if (dist / (Math.Max(1, elapsedMs) / 1000.0) < PalmPromoteMinSpeedDipPerSec) return false;
        if (_isTouchPanning && _panPointerId.HasValue && _panPointerId != e.Pointer.Id &&
            _downTouchIds.Contains(_panPointerId.Value)) return false;

        MarginLog($"PROMOTE rejected contact pointerId={e.Pointer.Id} dist={dist:F0} in {elapsedMs}ms");
        _rejectedPalmPointerId = null;
        StopFling();
        var p = GetStablePanPosition(e);
        _isTouchPanning = true;
        _panPointerId = e.Pointer.Id;
        _lastPanEventTicks = Environment.TickCount64;
        _touchPanAxis = PanAxis.Undecided;
        _lastTouchPosition = p;
        _panStartPosition = p;
        _touchSettleUntilUtc = null;
        BeginVelocityTracking(e);
        e.Pointer.Capture(_inkAreaGrid);
        return true;
    }

    private void OnMarginTouchMoved(object? sender, PointerEventArgs e)
    {
        // Ignore a contact rejected as a palm at press time — never let it feed
        // _lastTouchPosition, even if a genuine scroll finger is panning concurrently.
        if (_rejectedPalmPointerId == e.Pointer.Id && !TryPromoteRejectedContact(e)) return;

        if (_isTouchPanningScrollbar)
        {
            if (e.Pointer.Type != PointerType.Touch || _scrollRail == null) return;
            DragRailTo(e.GetPosition(_scrollRail).Y);
            e.Handled = true;
            return;
        }

        if (!_isTouchPanning)
        {
            if (!_loggedFirstMove) { MarginLog($"Moved but _isTouchPanning=false type={e.Pointer.Type}"); _loggedFirstMove = true; }
            return;
        }
        _loggedFirstMove = false;
        if (e.Pointer.Type != PointerType.Touch) return;
        if (_panPointerId.HasValue && _panPointerId != e.Pointer.Id)
        {
            if (ScrollTrace.Enabled) Trace($"move-ignored id={e.Pointer.Id} owner={_panPointerId}");
            return;
        }
        if (_paragraphScrollViewer == null) { MarginLog("Moved: sv null"); return; }

        var currentPos = GetStablePanPosition(e);
        var nowTicks = Environment.TickCount64;
        var eventDtMs = Math.Max(1, nowTicks - _lastPanEventTicks);
        _lastPanEventTicks = nowTicks;

        if (_touchSettleUntilUtc.HasValue)
        {
            var settleDx = currentPos.X - _touchSettleOrigin.X;
            var settleDy = currentPos.Y - _touchSettleOrigin.Y;
            var breakout = settleDx * settleDx + settleDy * settleDy >=
                           AnnotationTouchSettleBreakoutDip * AnnotationTouchSettleBreakoutDip;
            if (!breakout && DateTime.UtcNow < _touchSettleUntilUtc.Value)
            {
                // Still settling — absorb the movement without scrolling and re-baseline both
                // the delta reference and the axis-lock's displacement origin to this position,
                // so a palm that drifts while landing and then goes still never accumulates
                // enough displacement to trigger a scroll once the window ends.
                _lastTouchPosition = currentPos;
                _panStartPosition = currentPos;
                e.Handled = true;
                return;
            }
            _touchSettleUntilUtc = null;
        }

        var deltaX = _lastTouchPosition.X - currentPos.X;
        var deltaY = _lastTouchPosition.Y - currentPos.Y;

        // Teleport guard — see PanTeleportMinDeltaDip. Drop the event, re-baseline, and discard
        // velocity history so the glitch can neither scroll nor launch a fling.
        var jump = Math.Max(Math.Abs(deltaX), Math.Abs(deltaY));
        if (jump > PanTeleportMinDeltaDip && jump / (eventDtMs / 1000.0) > PanTeleportMinSpeedPxPerSec)
        {
            MarginLog($"REJECT teleport jump={jump:F0}px dt={eventDtMs}ms");
            _lastTouchPosition = currentPos;
            _panStartPosition = currentPos;
            _touchVelocity.Reset();
            _touchVelocityX.Reset();
            e.Handled = true;
            return;
        }

        if (_touchPanAxis == PanAxis.Undecided)
        {
            // Compare against the press-down point, not the previous move event: a slow drag
            // arrives as many small per-event deltas that individually never clear the threshold,
            // so gating on per-event delta effectively never decides an axis. Total displacement
            // since press is what "has the finger moved far enough" actually means.
            var totalDeltaX = _panStartPosition.X - currentPos.X;
            var totalDeltaY = _panStartPosition.Y - currentPos.Y;
            if (Math.Abs(totalDeltaX) > 8 || Math.Abs(totalDeltaY) > 8)
            {
                // Vertical-first: only a near-horizontal swipe (within ~20° of horizontal) triggers H-scroll.
                // K=2.75 means deltaX must be >2.75× deltaY; lower = easier to trigger H.
                const double HScrollBias = 2.75;
                _touchPanAxis = (_hScrollLocked || Math.Abs(totalDeltaX) <= Math.Abs(totalDeltaY) * HScrollBias)
                    ? PanAxis.Vertical
                    : PanAxis.Horizontal;
                // Capture here for text-body touches (margin captures on press; calling again is a no-op).
                e.Pointer.Capture(_inkAreaGrid);
            }
        }

        if (_touchPanAxis == PanAxis.Horizontal && _contentHScrollContainer != null)
        {
            var offsetBefore = _contentHScrollContainer.Offset.X;
            var maxX = Math.Max(0, _contentHScrollContainer.Extent.Width - _contentHScrollContainer.Viewport.Width);
            var newX = Math.Clamp(offsetBefore + deltaX, 0, maxX);
            _contentHScrollContainer.Offset = new Vector(newX, _contentHScrollContainer.Offset.Y);
            HScrollDiagLog($"H-pan write deltaX={deltaX:F1} offsetBefore={offsetBefore:F1} newX={newX:F1}");
            CaptureAndPersistPan(newX);
        }
        else if (_touchPanAxis == PanAxis.Vertical)
        {
            var maxY = Math.Max(0, _paragraphScrollViewer.Extent.Height - _paragraphScrollViewer.Viewport.Height);
            var newY = Math.Clamp(_paragraphScrollViewer.Offset.Y + deltaY, 0, maxY);
            if (ScrollTrace.Enabled)
                Trace($"move id={e.Pointer.Id} fingerY={currentPos.Y:F1} dy={deltaY:+0.0;-0.0;0.0} y={_paragraphScrollViewer.Offset.Y:F1}->{newY:F1} fling={(_fling != null ? "Y" : "n")}");
            _paragraphScrollViewer.Offset = new Vector(_paragraphScrollViewer.Offset.X, newY);
        }

        RecordVelocitySamples(e, currentPos);

        _lastTouchPosition = currentPos;
        e.Handled = true;
    }

    // A cancelled touch takes the capture away with no release.
    private void OnMarginTouchCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_isTouchPanningScrollbar) return;
        _downTouchIds.Remove(e.Pointer.Id);
        EndTouchRailDrag();
    }

    private void EndTouchRailDrag()
    {
        var wasDragging = _isDraggingProgressBar;
        _isTouchPanningScrollbar = false;
        _isPressedOnTrack = false;
        _isDraggingProgressBar = false;
        if (_scrollRail != null) _scrollRail.IsHeld = false;
        ShowScrollRail();
        // Flag cleared first so ScrollToFraction takes the loading path.
        if (wasDragging) ReleaseThumb();
    }

    private void OnMarginTouchReleased(object? sender, PointerReleasedEventArgs e)
    {
        _downTouchIds.Remove(e.Pointer.Id);

        if (ScrollTrace.Enabled)
            Trace($"release id={e.Pointer.Id} type={e.Pointer.Type} pan={(_isTouchPanning ? "Y" : "n")} owner={_panPointerId?.ToString() ?? "-"} " +
                  $"axis={_touchPanAxis} y={_paragraphScrollViewer?.Offset.Y:F1} down=[{string.Join(",", _downTouchIds)}]" +
                  (_isTouchPanning && _panPointerId.HasValue && _panPointerId != e.Pointer.Id ? "  (non-owner: ignored)" : ""));

        if (_rejectedPalmPointerId == e.Pointer.Id)
        {
            _rejectedPalmPointerId = null;
            MarginLog($"Released rejected palm pointerId={e.Pointer.Id}");
            return;
        }

        MarginLog($"Released _isTouchPanning={_isTouchPanning} scrollbar={_isTouchPanningScrollbar} type={e.Pointer.Type}");

        if (_isTouchPanningScrollbar)
        {
            EndTouchRailDrag();
            e.Pointer.Capture(null);
            return;
        }

        if (!_isTouchPanning || e.Pointer.Type != PointerType.Touch) return;
        // A non-owner contact lifting (resting finger/palm) must not end the owner's pan or fling.
        if (_panPointerId.HasValue && _panPointerId != e.Pointer.Id) return;

        _isTouchPanning = false;
        _panPointerId = null;
        _touchSettleUntilUtc = null;
        e.Pointer.Capture(null);
        // Only consume if we actually scrolled; a tap with no movement must reach the list item.
        if (_touchPanAxis != PanAxis.Undecided)
            e.Handled = true;
        else if (!PlatformHelper.IsDesktop)
            // A tap anywhere on the canvas (margins, gaps between paragraphs) reveals the rail, like a tap on text.
            ShowScrollRail();

        StartFlingFromRelease(e);

        // Catch up any trim that was deferred while panning — harmless no-op if a fling just
        // started instead (ShouldDeferWindowWorkForCoast defers it again until the coast ends).
        ScheduleWindowBoundsCheck();
    }

    // ── Fling (momentum scroll) ──────────────────────────────────────────────
    //
    // Physics lives in FlingPhysics/Fling (Android's spline fling: distance grows ~v^1.74, so a hard flick
    // travels many screens while a gentle one barely coasts) and velocity estimation in TouchVelocityTracker
    // (quadratic fit over the last ~100ms of OS-timestamped samples). This is only the glue: collect samples,
    // launch on release, step the animation once per rendered frame, and cooperate with chapter windowing.

    private static readonly FlingTuning FlingSettings = FlingTuning.Default;

    // A frame arriving later than this was starved by layout work (adding a chapter costs 150-720ms). The fling's
    // clock advances by at most this much per frame, so the coast pauses through the stall and then resumes
    // smoothly, instead of jumping ahead by a whole stall's worth of distance or being cut short.
    private const double FlingMaxStepMs = 50;

    // A UI thread starved for longer than this means the user's attention has moved on: drop the coast.
    private const double FlingAbandonAfterMs = 1500;

    private bool IsFlinging => _fling != null;

    private void BeginVelocityTracking(PointerEventArgs e)
    {
        // Use the OS event time only if it is on the same clock as ours; otherwise fall back to the wall clock
        // for the whole gesture (never mix the two within one gesture).
        _touchUseEventTime = e.Timestamp != 0 && Math.Abs((long)e.Timestamp - Environment.TickCount64) < 5000;
        _touchVelocity.Reset();
        _touchVelocityX.Reset();
        _lastVelocitySampleMs = PointerTimeMs(e);
        var start = GetStablePanPosition(e);
        _touchVelocity.Add(_lastVelocitySampleMs, start.Y);
        _touchVelocityX.Add(_lastVelocitySampleMs, start.X);
    }

    private long PointerTimeMs(PointerEventArgs e) =>
        _touchUseEventTime ? (long)e.Timestamp : Environment.TickCount64;

    private void RecordVelocitySamples(PointerEventArgs e, Point currentPos)
    {
        var nowMs = PointerTimeMs(e);

        if (_touchUseEventTime && _contentHScrollContainer != null && nowMs > _lastVelocitySampleMs)
        {
            // Every position the OS reported since the last event. Avalonia gives these points no timestamps of
            // their own, but touch samples arrive at a steady rate, so spreading them evenly across the interval
            // between the two OS event times is accurate, and stops a late handler (busy UI thread) from
            // squashing several moves into one long, misleading interval.
            var points = e.GetIntermediatePoints(_contentHScrollContainer);
            var n = points.Count;
            for (var i = 0; i < n - 1; i++)
            {
                var t = _lastVelocitySampleMs + (nowMs - _lastVelocitySampleMs) * (i + 1) / n;
                _touchVelocity.Add(t, points[i].Position.Y);
                _touchVelocityX.Add(t, points[i].Position.X);
            }
        }

        _touchVelocity.Add(nowMs, currentPos.Y);
        _touchVelocityX.Add(nowMs, currentPos.X);
        _lastVelocitySampleMs = nowMs;
    }

    private void StartFlingFromRelease(PointerEventArgs e)
    {
        // Each axis flings only for a pan locked to it: the other axis always has some incidental wobble.
        var horizontal = _touchPanAxis == PanAxis.Horizontal;
        var tracker = horizontal ? _touchVelocityX : _touchVelocity;
        if (_touchPanAxis is not (PanAxis.Vertical or PanAxis.Horizontal))
        {
            _touchVelocity.Reset();
            _touchVelocityX.Reset();
            return;
        }

        if (!tracker.TryGetVelocity(PointerTimeMs(e), out var fingerVelocity))
        {
            if (ScrollTrace.Enabled) Trace($"fling-none id={e.Pointer.Id} ({tracker.Count} samples, finger stopped or too few)");
            if (EnableScrollDebugLogging)
                Console.WriteLine($"[{ScrollLogTag}] fling: no launch ({tracker.Count} samples, finger stopped or too few)");
            return;
        }

        // Finger moving up (or left) scrolls the content down (or right): offset increasing.
        StartFlingOnAxis(-fingerVelocity, horizontal);
    }

    private void StartFling(double velocity) => StartFlingOnAxis(velocity, horizontal: false);

    private void StartFlingOnAxis(double velocity, bool horizontal)
    {
        var fling = Fling.Create(velocity, FlingSettings);
        if (ScrollTrace.Enabled)
            Trace(fling == null
                ? $"fling-none release={velocity:F0}dip/s below minimum"
                : $"fling-start release={velocity:F0}dip/s launch={fling.Velocity:F0}dip/s distance={fling.TotalDistance:F0} " +
                  $"duration={fling.Duration * 1000:F0}ms y={_paragraphScrollViewer?.Offset.Y:F1}");
        if (fling == null)
        {
            if (EnableScrollDebugLogging)
                Console.WriteLine($"[{ScrollLogTag}] fling: no launch, release {velocity:F0}dip/s below minimum");
            return;
        }

        if (EnableScrollDebugLogging)
            Console.WriteLine($"[{ScrollLogTag}] fling START release={velocity:F0}dip/s launch={fling.Velocity:F0}dip/s " +
                $"distance={fling.TotalDistance:F0}dip duration={fling.Duration * 1000:F0}ms");

        StartMotion(fling, horizontal);
    }

    private void StartMotion(IScrollMotion motion, bool horizontal = false)
    {
        _fling = motion;
        _flingHorizontal = horizontal;
        // Key glides and sideways flings are not traced as (vertical) reversals.
        _traceFlingSign = horizontal ? 0 : Math.Sign(motion is Fling f ? f.Velocity : 0);
        _flingFrameCount = 0;
        _flingLastTimestamp = Stopwatch.GetTimestamp();
        QueueFlingFrame();
    }

    private void QueueFlingFrame()
    {
        // A stale callback from a previous fling may still be pending; it will drive this one.
        if (_flingFrameQueued) return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null)
        {
            StopFling();
            return;
        }

        _flingFrameQueued = true;
        topLevel.RequestAnimationFrame(OnFlingFrame);
    }

    private void OnFlingFrame(TimeSpan frameTime)
    {
        _flingFrameQueued = false;
        if (_fling is not { } fling) return;
        if (_paragraphScrollViewer == null || (_flingHorizontal && _contentHScrollContainer == null))
        {
            StopFling();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var realDtMs = Stopwatch.GetElapsedTime(_flingLastTimestamp, now).TotalMilliseconds;
        _flingLastTimestamp = now;
        _flingFrameCount++;

        if (realDtMs > FlingAbandonAfterMs)
        {
            if (EnableScrollDebugLogging)
                Console.WriteLine($"[{ScrollLogTag}] fling ABANDONED frame#{_flingFrameCount} realDt={realDtMs:F0}ms (UI thread starved)");
            StopFling();
            return;
        }

        var delta = fling.Advance(Math.Min(realDtMs, FlingMaxStepMs) / 1000.0);

        if (_flingHorizontal)
        {
            var hsv = _contentHScrollContainer!;
            var maxX = Math.Max(0, hsv.Extent.Width - hsv.Viewport.Width);
            var newX = Math.Clamp(hsv.Offset.X + delta, 0, maxX);
            hsv.Offset = new Vector(newX, hsv.Offset.Y);
            if (fling.IsFinished || (delta < 0 && newX <= 0) || (delta > 0 && newX >= maxX))
            {
                StopFling(fling.IsFinished ? "finished" : "bound-hit");
                return;
            }
            QueueFlingFrame();
            return;
        }

        var maxY = Math.Max(0, _paragraphScrollViewer.Extent.Height - _paragraphScrollViewer.Viewport.Height);
        var newOffset = Math.Clamp(_paragraphScrollViewer.Offset.Y + delta, 0, maxY);
        var offsetBeforeFrame = _paragraphScrollViewer.Offset.Y;
        _paragraphScrollViewer.Offset = new Vector(_paragraphScrollViewer.Offset.X, newOffset);

        if (ScrollTrace.Enabled)
            Trace($"frame #{_flingFrameCount} dt={realDtMs:F1}ms delta={delta:+0.0;-0.0;0.0} v={fling.CurrentVelocity:F0} " +
                  $"y={offsetBeforeFrame:F1}->{newOffset:F1} (read back {_paragraphScrollViewer.Offset.Y:F1}) maxY={maxY:F0}");

        if (EnableScrollDebugLogging)
            Console.WriteLine($"[{ScrollLogTag}] fling frame#{_flingFrameCount} realDt={realDtMs:F1}ms delta={delta:F1} " +
                $"v={fling.CurrentVelocity:F0}dip/s offsetY={newOffset:F0} maxY={maxY:F0}");

        if (fling.IsFinished || (delta < 0 && newOffset <= 0) || (delta > 0 && newOffset >= maxY))
        {
            if (EnableScrollDebugLogging)
                Console.WriteLine($"[{ScrollLogTag}] fling STOP {(fling.IsFinished ? "finished" : "bound hit")} after {_flingFrameCount} frames");
            StopFling(fling.IsFinished ? "finished" : "bound-hit");
            return;
        }

        QueueFlingFrame();
    }

    private void StopFling(string reason = "other")
    {
        if (_fling == null) return;
        if (ScrollTrace.Enabled)
            Trace($"fling-stop reason={reason} y={_paragraphScrollViewer?.Offset.Y:F1} deferredWork={(_deferredWindowWorkDuringCoast ? "Y" : "n")}");
        _fling = null;   // a still-pending frame callback sees this and does nothing

        // Persist the sideways position once, not per frame (it writes a file).
        if (_flingHorizontal && _contentHScrollContainer != null)
            CaptureAndPersistPan(_contentHScrollContainer.Offset.X);
        _flingHorizontal = false;

        // Run any window work that was skipped while the coast was in flight. Posted rather
        // than called inline so it lands after the coast's final layout settles, and so this
        // stays cheap when nothing was actually deferred.
        if (!_deferredWindowWorkDuringCoast) return;
        _deferredWindowWorkDuringCoast = false;
        if (EnableScrollDebugLogging)
            Console.WriteLine($"[{ScrollLogTag}] coast ended — running deferred window check");
        Dispatcher.UIThread.Post(() =>
        {
            if (ScrollTrace.Enabled)
                Trace($"deferred-window-work run y={_paragraphScrollViewer?.Offset.Y:F1} pan={(_isTouchPanning ? "Y" : "n")} fling={(_fling != null ? "Y" : "n")}");
            CheckWindowExtend();
            CheckWindowBounds();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Scrolls the scripture for Up/Down/PageUp/PageDown. Returns false if the key is not one of those or this view
    /// can't scroll right now. Deciding whether the key belongs to the reader at all is the caller's job.
    /// </summary>
    public bool TryScrollByKey(Key key)
    {
        if (_paragraphScrollViewer == null) return false;
        if (this.FindControl<Grid>("CompactLookupOverlay") is { IsVisible: true }) return false;

        double delta = key switch
        {
            Key.Up       => -50.0,
            Key.Down     => +50.0,
            Key.PageUp   => -_paragraphScrollViewer.Viewport.Height,
            Key.PageDown => +_paragraphScrollViewer.Viewport.Height,
            _            => 0.0,
        };

        if (delta == 0.0) return false;

        if (_fling is KeyGlide glide)
        {
            glide.Retarget(delta);
        }
        else
        {
            StopFling();
            StartMotion(new KeyGlide(delta));
        }

        return true;
    }

    private void OnMarginMouseWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_paragraphScrollViewer == null) return;

        // Delta.Y is +1 per notch scrolling up, -1 scrolling down.
        // Match the ~50 px/notch step Avalonia's ScrollViewer uses for pixel content.
        const double ScrollStep = 50.0;
        var newY = _paragraphScrollViewer.Offset.Y - e.Delta.Y * ScrollStep;
        var maxY = Math.Max(0, _paragraphScrollViewer.Extent.Height - _paragraphScrollViewer.Viewport.Height);
        _paragraphScrollViewer.Offset = new Vector(_paragraphScrollViewer.Offset.X, Math.Clamp(newY, 0, maxY));
        e.Handled = true;
    }

    private void OnHorizontalWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.X == 0 || _contentHScrollContainer == null || _hScrollLocked) return;
        const double ScrollStep = 50.0;
        var maxX = Math.Max(0, _contentHScrollContainer.Extent.Width - _contentHScrollContainer.Viewport.Width);
        var newX = Math.Clamp(_contentHScrollContainer.Offset.X - e.Delta.X * ScrollStep, 0, maxX);
        _contentHScrollContainer.Offset = new Vector(newX, _contentHScrollContainer.Offset.Y);
        CaptureAndPersistPan(newX);
        e.Handled = true;
    }

    // ── Journal integration ───────────────────────────────────────────────────

    public void SetActiveJournalName(string? name)
    {
        _activeJournalName = name;
        ApplyActiveJournalLabel();
    }

    // The name chip can claim up to ~140dip, which would crush the title on a phone, so it's hidden when compact.
    private void ApplyActiveJournalLabel()
    {
        if (_activeJournalLabel == null) return;
        _activeJournalLabel.Text = _activeJournalName;
        _activeJournalLabel.IsVisible = _activeJournalName != null && !_isCompactHeader;
    }

    public void SetJournalFlyoutOpen(bool open)
    {
        if (_journalsHeaderButton == null) return;
        if (open)
            _journalsHeaderButton.Classes.Add("flyout-open");
        else
            _journalsHeaderButton.Classes.Remove("flyout-open");
    }

    public void SetUnsavedBadgeVisible(bool visible)
    {
        if (_journalUnsavedBadge != null)
            _journalUnsavedBadge.IsVisible = visible;
    }

    public void LoadJournalStrokes(IReadOnlyList<JournalInkStroke> strokes)
    {
        var migrated = MigrateStrokeAnchors(strokes);
        _inkOverlay?.LoadJournalStrokes(migrated);
        UpdateDesktopJournalInkAreaWidth();
    }

    /// <param name="keepPosition">False when the caller navigates straight afterwards.</param>
    public void SetJournalLayout(JournalLayout? layout, bool keepPosition = true)
    {
        // Read the position first: applying the layout below can move what is on screen.
        var vm = DataContext as ScriptureViewModel;
        var (chapter, verse) = (vm?.SelectedLookupChapter ?? 1, vm?.SelectedLookupVerse ?? 1);
        var shapeBefore = TextShape();

        _activeLayoutEngineVersion = layout?.LayoutEngineVersion is > 0
            ? layout.LayoutEngineVersion
            : JournalLayout.CurrentVersion;
        _journalActive = layout != null;
        ApplyParagraphTemplateForLayout();
        UpdateResponsiveRightMargin(); // depends on the version and on whether a journal is active

        // Refresh the version-dependent display flags on all displayed paragraphs, unless another list replaces them.
        var swapsList = vm != null && !ReferenceEquals(vm.ParagraphsFor(_activeLayoutEngineVersion), _paragraphs);
        for (var i = 0; i < _windowedItems.Count && !swapsList; i++)
        {
            var para = _windowedItems[i];
            var prepared = PrepareForDisplay(para);
            if (!ReferenceEquals(prepared, para))
                _windowedItems[i] = prepared;
        }

        if (_paragraphList == null) return;

        if (layout == null)
        {
            // Restore defaults
            // Desktop without a journal: cap the column so an ultrawide window does not stretch the lines, and
            // centre it. Phones are narrower than the cap anyway.
            _paragraphList.MaxWidth = PlatformHelper.IsDesktop ? ReaderMaxWidthDip : double.PositiveInfinity;
            _paragraphList.HorizontalAlignment = PlatformHelper.IsDesktop
                ? HorizontalAlignment.Center
                : HorizontalAlignment.Stretch;
            _paragraphList.Margin = new Thickness(0);
            _paragraphList.FontSize = 19;
            ApplyReadingText();
            if (_inkAreaGrid != null) { _inkAreaGrid.MinWidth = 0; _inkAreaGrid.Width = double.NaN; }
            _hScrollLocked = false;
            UpdateHScrollLockButton();
            if (_hScrollLockButton != null) _hScrollLockButton.IsVisible = false;
            _journalHomePanX = 0;
            _journalHScrollNeedsReset = false;
            // No journal: disable the H-scroll container so it measures its child with the
            // real finite viewport width (not infinity), which is what makes paragraphs wrap.
            // Journal mode needs "Hidden" (still pannable, infinite measure) for its H-scroll buffer.
            if (_contentHScrollContainer != null)
                _contentHScrollContainer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        }
        else
        {
            if (_contentHScrollContainer != null)
                // Desktop has no touch-drag panning, so it needs a real, visible, mouse-draggable
                // scrollbar (Auto) to reach ink drawn outside the centered column's normal extent.
                // Mobile keeps the invisible "Hidden" buffer it pans by touch drag instead.
                _contentHScrollContainer.HorizontalScrollBarVisibility = PlatformHelper.IsDesktop
                    ? ScrollBarVisibility.Auto
                    : ScrollBarVisibility.Hidden;

            if (layout.TextColumnWidthDip > 0)
            {
                _paragraphList.MaxWidth = layout.TextColumnWidthDip;
                if (PlatformHelper.IsDesktop)
                {
                    _paragraphList.HorizontalAlignment = HorizontalAlignment.Center;
                    // From v5 the column keeps its width in a narrower window, which then scrolls sideways: if it
                    // shrank, the text would wrap differently under the ink. Older journals have always shrunk.
                    if (_inkAreaGrid != null)
                        _inkAreaGrid.MinWidth = _activeLayoutEngineVersion >= JournalLayout.TypographyVersion
                            ? layout.TextColumnWidthDip
                            : 0;
                }
                else
                {
                    _paragraphList.HorizontalAlignment = HorizontalAlignment.Left;
                    _paragraphList.Margin = new Thickness(LeftBufferDip, 0, 0, 0);
                    if (_inkAreaGrid != null) _inkAreaGrid.MinWidth = layout.TextColumnWidthDip + LeftBufferDip + RightBufferDip;
                    if (_hScrollLockButton != null) _hScrollLockButton.IsVisible = true;
                    // Home sits the text at its own padding from the left edge: spare room is on the right, for notes.
                    _journalHomePanX = LeftBufferDip;
                    _journalHScrollNeedsReset = true;
                    _lastAppliedJournalPanX = null; // fresh settle-cycle: don't compare against a stale prior convergence
                    HScrollDiagLog($"SetJournalLayout(mobile): TextColumnWidthDip={layout.TextColumnWidthDip:F1} " +
                        $"LeftMarginDip={layout.LeftMarginDip:F1} homePanX={_journalHomePanX:F1} " +
                        $"inkAreaGrid.Bounds={_inkAreaGrid?.Bounds} contentHScroll.Bounds={_contentHScrollContainer?.Bounds} " +
                        $"viewport={_contentHScrollContainer?.Viewport} extent={_contentHScrollContainer?.Extent} " +
                        $"hScrollLocked={_hScrollLocked}");
                }
            }
            else if (!PlatformHelper.IsDesktop)
            {
                _hScrollLocked = false;
                UpdateHScrollLockButton();
                if (_hScrollLockButton != null) _hScrollLockButton.IsVisible = false;
            }

            if (layout.FontSizeDip > 0)
                _paragraphList.FontSize = layout.FontSizeDip;
            SetReadingSize(layout.FontSizeDip > 0 ? layout.FontSizeDip : ReadingTextSize.DefaultSize,
                layout.LineHeightDip > 0 ? layout.LineHeightDip : ReadingTextSize.DefaultLineHeight);

            if (_activeLayoutEngineVersion >= JournalLayout.TypographyVersion)
                _paragraphList.FontFamily = ReadingFont.FromJournal(layout.FontFamily);
            else if (!string.IsNullOrEmpty(layout.FontFamily))
                _paragraphList.FontFamily = new Avalonia.Media.FontFamily(layout.FontFamily);
            else
                _paragraphList.ClearValue(FontFamilyProperty); // the app's font, not the reader's choice
        }

        // Another list always moves the text, and laying out the outgoing one in the new shape would be wasted.
        ShowParagraphsForLayout(chapter, verse, keepPosition, reflowed: swapsList || TextShape() != shapeBefore);

        // Update ink canvas text-column offset and expand InkAreaGrid for H-scroll after layout settles.
        Dispatcher.UIThread.Post(() =>
        {
            UpdateJournalInkAreaGridWidth();
            UpdateDesktopJournalInkAreaWidth();
            UpdateInkTextColumnOffset();
        }, DispatcherPriority.Loaded);
    }

    // What decides where lines fall: the laid-out column width (not the settings, which can change without
    // effect), the font and its size, and the paragraph shapes. The older templates set their own font sizes.
    private (double? Width, Thickness? Padding, double? Gutter, FontFamily? Font, double? Size, double? LineHeight,
        string Template, bool CompactPoetry) TextShape()
    {
        _paragraphList?.UpdateLayout();
        return (_paragraphList?.Bounds.Width, _paragraphList?.Padding, Resources["ParagraphGutterWidthDip"] as double?,
            _paragraphList?.FontFamily, _paragraphList?.GetValue(ScriptureTextBlock.ReadingSizeProperty),
            _paragraphList?.GetValue(ScriptureTextBlock.ReadingLineHeightProperty), _paragraphTemplate,
            _activeLayoutEngineVersion >= 2);
    }

    // After a layout change: show that layout's paragraph list (a book with an introduction has a different one from
    // v4 on) and, if the text moved, return to where the reader was. Rebuilding the window raises the chapter
    // exit/enter events, which reload ink.
    private async void ShowParagraphsForLayout(int chapter, int verse, bool keepPosition, bool reflowed)
    {
        if (_paragraphList == null || DataContext is not ScriptureViewModel vm) return;

        var paragraphs = vm.ParagraphsFor(_activeLayoutEngineVersion);
        var swap = !ReferenceEquals(paragraphs, _paragraphs);
        if (!swap && !(keepPosition && reflowed)) return;

        // The size and spacing buttons invite quick taps: only the last reflow lets the header follow scrolling again.
        var request = keepPosition ? ++_reflowRequest : _reflowRequest;
        if (keepPosition)
        {
            _suppressReaderProgressSync = true;
            _reflowTarget = (chapter, verse);
        }

        try
        {
            if (swap)
            {
                _paragraphs = paragraphs;
                RebuildChapterGroups();
                ReinitializeWindow();
            }

            if (keepPosition)
                await ScrollToReferenceAsync(chapter, verse);
        }
        finally
        {
            if (keepPosition && request == _reflowRequest)
            {
                _suppressReaderProgressSync = false;
                _reflowTarget = null;
            }
        }
    }

    // Applies the margins either side of the text (see ReadingMargins), and the right touch zone that goes with them.
    private void UpdateResponsiveRightMargin()
    {
        if (_paragraphList == null || _contentHScrollContainer == null) return;

        var viewportWidth = _contentHScrollContainer.Viewport.Width;
        if (viewportWidth <= 0) return;

        var (leftMargin, rightMargin) = ReadingMargins.For(_activeLayoutEngineVersion, _journalActive, viewportWidth);

        // From layout v3 the right margin is a gutter inside each paragraph (so footnote chips can live in it); the
        // legacy layout still takes it from the list's padding. The text column is identical either way.
        var padding = _paragraphList.Padding;
        _paragraphList.Padding = new Thickness(leftMargin, padding.Top,
            _paragraphTemplate == LegacyParagraphTemplate ? rightMargin : 0, padding.Bottom);
        Resources["ParagraphGutterWidth"] = new GridLength(rightMargin);
        Resources["ParagraphGutterWidthDip"] = rightMargin;

        if (_rightMarginTouchZone != null)
            _rightMarginTouchZone.Width = rightMargin;
    }

    private void UpdateJournalInkAreaGridWidth()
    {
        if (_inkAreaGrid == null || _contentHScrollContainer == null || _journalHomePanX <= 0)
        {
            HScrollDiagLog($"UpdateJournalInkAreaGridWidth bail: inkAreaGrid={_inkAreaGrid != null} " +
                $"hScroll={_contentHScrollContainer != null} homePanX={_journalHomePanX:F1}");
            return;
        }
        var viewportWidth = _contentHScrollContainer.Viewport.Width;
        if (viewportWidth <= 0)
        {
            HScrollDiagLog("UpdateJournalInkAreaGridWidth bail: viewportWidth<=0");
            return;
        }
        _inkAreaGrid.Width = viewportWidth + LeftBufferDip + RightBufferDip;
        HScrollDiagLog($"UpdateJournalInkAreaGridWidth applied: viewportWidth={viewportWidth:F1} " +
            $"newInkAreaGridWidth={_inkAreaGrid.Width:F1}");
    }

    // Desktop journal mode: grows InkAreaGrid symmetrically around the centered text column so
    // any loaded stroke's full extent is reachable via the (Auto-visible) horizontal scrollbar,
    // then re-centers the viewport on the column so the default view is unchanged when nothing
    // overflows. Strokes are stored column-relative (X=0 at the column's left edge, see
    // InkOverlayCanvas.ToContent), so the naturally-visible content range without any extra width
    // is [(columnWidth-baseWidth)/2, (columnWidth+baseWidth)/2] regardless of grid width;
    // anything beyond that on either side needs the grid widened by that much (doubled, since
    // growth is symmetric) to stay scrollable to.
    private void UpdateDesktopJournalInkAreaWidth()
    {
        if (!PlatformHelper.IsDesktop || !_journalActive || _inkAreaGrid == null || _contentHScrollContainer == null
            || _paragraphList == null || double.IsPositiveInfinity(_paragraphList.MaxWidth) || _paragraphList.MaxWidth <= 0)
            return;

        var viewportWidth = _contentHScrollContainer.Viewport.Width;
        if (viewportWidth <= 0) return;

        var columnWidth = _paragraphList.MaxWidth;
        // A v5 column can be wider than the window (see SetJournalLayout); it is then shown from its left edge.
        var baseWidth = Math.Max(viewportWidth, _inkAreaGrid.MinWidth);
        var requiredWidth = baseWidth;

        var extent = _inkOverlay?.GetStrokeContentXExtent();
        if (extent is { } e)
        {
            var visibleLeft  = (columnWidth - baseWidth) / 2.0;
            var visibleRight = (columnWidth + baseWidth) / 2.0;
            var overflowLeft  = Math.Max(0, visibleLeft - e.MinX);
            var overflowRight = Math.Max(0, e.MaxX - visibleRight);
            var overflow = Math.Max(overflowLeft, overflowRight);
            if (overflow > 0)
                requiredWidth = baseWidth + 2 * (overflow + DesktopExtentPaddingDip);
        }

        var previousWidth = _inkAreaGrid.Width;
        if (!double.IsNaN(previousWidth) && Math.Abs(previousWidth - requiredWidth) < 0.5)
            return;

        _inkAreaGrid.Width = requiredWidth;
        _contentHScrollContainer.Offset = new Vector((requiredWidth - baseWidth) / 2.0, 0);
    }

    private void UpdateInkTextColumnOffset()
    {
        if (_inkOverlay == null || _paragraphList == null) return;
        _inkOverlay.UpdateTextColumnOffsetX(_paragraphList.Bounds.X);
    }

    private static async Task LoadUiPrefsAsync()
    {
        var (portraitX, landscapeX) = await _uiPrefsStore.LoadJournalPanAsync();
        _portraitPanX = portraitX;
        _landscapePanX = landscapeX;
    }
}


