using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Models;
using MyBibleApp.Services;
using MyBibleApp.Services.Sync;
using MyBibleApp.ViewModels;

namespace MyBibleApp.Views;

public partial class AppShellView : UserControl
{
    private Grid?             _contentGrid;
    private GridSplitter?     _paneSplitter;
    private MainView?         _primaryView;
    private MainView?         _secondaryView;
    private StackPanel?       _tabButtonsHost;
    private bool              _isSplit;
    private bool              _isPortrait;
    private bool              _secondaryPaneActive;
    private TopLevel?         _keyTopLevel;
    private int               _orientationVersion;
    private DebugPointerView? _debugPointerView;
    private DebugDrawingView? _debugDrawingView;
    private SyncDebugView?    _syncDebugView;
    private ThemeResourcesDebugView? _themeResourcesDebugView;
    private LocalStorageDebugView? _localStorageDebugView;
    private DebugLogsView? _debugLogsView;
    private BibleReadingView? _bibleReadingView;
    private readonly AppViewModel _appVM = new();
    private readonly List<ScriptureViewModel> _tabs = [];
    private readonly Dictionary<ScriptureViewModel, PropertyChangedEventHandler> _tabHeaderHandlers = [];
    private readonly Dictionary<ScriptureViewModel, InkOverlayCanvas.InkState?> _tabInkStates = [];
    private readonly Dictionary<ScriptureViewModel, double?> _tabScrollOffsets = [];
    private readonly Dictionary<ScriptureViewModel, (int Chapter, int Verse)> _tabVersePositions = [];
    private readonly Dictionary<ScriptureViewModel, string?> _tabActiveJournalIds = [];
    private readonly Dictionary<ScriptureViewModel, List<JournalInkStroke>> _tabEphemeralStrokes = [];
    private readonly Dictionary<int, CancellationTokenSource> _pendingChapterLoads = [];
    private JournalFlyoutView? _journalFlyoutView;
    private JournalFlyoutViewModel? _journalFlyoutVm;
    private Border? _journalFlyoutDismissOverlay;
    private CancellationTokenSource? _persistTabsCts;
    private bool _persistTabsDisposed;
    private string _lastPersistedTabStateJson = string.Empty;
    private int _lastPersistedActiveIndex = -1;
    private int _activeTabIndex = -1;
    private bool _isRestoringTabs;

    // Startup tracing: stable tag so `adb logcat | grep MBA_STARTUP` isolates this from
    // everything else. Uses Console.WriteLine (not Debug.WriteLine — that's compiled out in
    // Release builds, and real-device testing may well be a Release APK) so it survives the
    // build config that's actually slow. Also mirrored into the in-app sync debug log for
    // desktop/no-adb sessions.
    private const string StartupLogTag = "MBA_STARTUP";
    private readonly Stopwatch _startupStopwatch = new();

    private void LogStartup(string message)
    {
        var elapsedMs = _startupStopwatch.ElapsedMilliseconds;
        var line = $"[{StartupLogTag}] +{elapsedMs,6}ms  {message}";
        Console.WriteLine(line);
        _appVM.AppendSyncDebugLog(line);
    }

    // Sign-in overlay tracking
    private PropertyChangedEventHandler? _authStateHandler;
    private TaskCompletionSource<bool>? _startupSignInPromptTcs;

    // Delete-confirm overlay
    private Panel? _deleteConfirmOverlay;
    private TextBlock? _deleteConfirmMessage;
    private TaskCompletionSource<bool>? _deleteConfirmTcs;

    // Split sizing policy
    private const double PreferredPaneMinWidth = 300;
    private const double AbsolutePaneMinWidth  = 180;
    private const double SplitterWidth         = 4;
    // The splitter's touch area reaches this far into each pane; only SplitterWidth is painted.
    private const double SplitterHitReach      = 12;
    private const double TabBarMinWidth        = 600;
    private const int TabStatePersistDebounceMilliseconds = 300;
    private Border?      _tabBar;

    public AppShellView()
    {
        InitializeComponent();

        _contentGrid    = this.FindControl<Grid>("ContentGrid");
        _paneSplitter   = this.FindControl<GridSplitter>("PaneSplitter");
        _primaryView    = this.FindControl<MainView>("MainView");
        _secondaryView  = this.FindControl<MainView>("SecondaryView");
        _tabButtonsHost = this.FindControl<StackPanel>("TabButtonsHost");
        _tabBar         = this.FindControl<Border>("TabBar");
        _debugPointerView = this.FindControl<DebugPointerView>("DebugView");
        _debugDrawingView = this.FindControl<DebugDrawingView>("DebugDrawingView");
        _syncDebugView    = this.FindControl<SyncDebugView>("SyncDebugView");
        _themeResourcesDebugView = this.FindControl<ThemeResourcesDebugView>("ThemeResourcesDebugView");
        _localStorageDebugView   = this.FindControl<LocalStorageDebugView>("LocalStorageDebugView");
        _debugLogsView           = this.FindControl<DebugLogsView>("DebugLogsView");
        _bibleReadingView = this.FindControl<BibleReadingView>("BibleReadingView");

        if (_bibleReadingView != null)
        {
            _bibleReadingView.DataContext = new BibleReadingViewModel(_appVM);
            _bibleReadingView.CloseRequested += OnBibleReadingCloseRequested;
            _bibleReadingView.ChapterNavigationRequested += OnBibleReadingChapterNavigationRequested;
        }

        _deleteConfirmOverlay = this.FindControl<Panel>("DeleteConfirmOverlay");
        _deleteConfirmMessage = this.FindControl<TextBlock>("DeleteConfirmMessage");
        var deleteConfirmOk = this.FindControl<Button>("DeleteConfirmOkButton");
        var deleteConfirmCancel = this.FindControl<Button>("DeleteConfirmCancelButton");
        if (deleteConfirmOk != null) deleteConfirmOk.Click += (_, _) => { _deleteConfirmTcs?.TrySetResult(true); HideDeleteConfirmOverlay(); };
        if (deleteConfirmCancel != null) deleteConfirmCancel.Click += (_, _) => { _deleteConfirmTcs?.TrySetResult(false); HideDeleteConfirmOverlay(); };

        _journalFlyoutVm = new JournalFlyoutViewModel(SharedSyncRuntime.Instance.JournalStore);
        _journalFlyoutView = this.FindControl<JournalFlyoutView>("JournalFlyoutView");
        if (_journalFlyoutView != null)
        {
            _journalFlyoutView.DataContext = _journalFlyoutVm;
            _journalFlyoutView.SaveAsRequested += OnSaveAsJournalRequested;
            _journalFlyoutView.DeleteRequested += OnJournalDeleteRequested;
        }
        _journalFlyoutDismissOverlay = this.FindControl<Border>("JournalFlyoutDismissOverlay");
        if (_journalFlyoutDismissOverlay != null)
            _journalFlyoutDismissOverlay.PointerPressed += (_, _) => CloseJournalFlyout();
        _journalFlyoutVm.JournalActivated += OnJournalActivated;
        _journalFlyoutVm.JournalDeactivated += OnJournalDeactivated;

        SharedSyncRuntime.Instance.SyncCoordinator.SyncProgress += OnSyncProgress;
        _appVM.BibleReadingProgressPulled += OnBibleReadingProgressPulled;

        DataContext = _appVM;

        // Give the secondary pane its own VM up front so it never inherits the
        // AppShell DataContext (which is the global AppViewModel).
        if (_secondaryView != null)
        {
            _secondaryView.DataContext = new ScriptureViewModel(_appVM);
            _secondaryView.MarkAsSecondaryPane();
        }

        _ = RestoreTabsAndAuthAsync();

        // Keyboard scrolling follows whichever split pane was pressed last.
        _primaryView?.AddHandler(PointerPressedEvent, (_, _) => _secondaryPaneActive = false,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        _secondaryView?.AddHandler(PointerPressedEvent, (_, _) => _secondaryPaneActive = true,
            RoutingStrategies.Tunnel, handledEventsToo: true);

        if (_primaryView != null) _primaryView.SplitToggled += OnSplitToggled;
        if (_secondaryView != null) _secondaryView.SplitToggled += OnSplitToggled;
        if (_primaryView != null) _primaryView.BibleReadingRequested += OnBibleReadingRequested;
        if (_primaryView != null) _primaryView.JournalsRequested += (_, _) => OnJournalFlyoutRequested(null, EventArgs.Empty);
        if (_primaryView != null) _primaryView.StrokeCompleted += OnStrokeCompleted;
        if (_primaryView != null) _primaryView.StrokeRemoved += OnStrokeRemoved;
        if (_primaryView != null)
        {
            _primaryView.ChapterEnteredWindow += OnChapterEnteredWindow;
            _primaryView.ChapterExitedWindow  += OnChapterExitedWindow;
            _primaryView.CrossReferenceNavigationRequested += OnCrossReferenceNavigationRequested;
        }
        if (_contentGrid != null) _contentGrid.SizeChanged += OnContentGridSizeChanged;
        this.SizeChanged += OnShellSizeChanged;
        AttachedToVisualTree += OnAttachedToVisualTree;

        TrackAuthState();
    }

    private void AddTabInternal(ScriptureViewModel vm, bool makeActive)
    {
        _tabs.Add(vm);
        _tabInkStates[vm] = null;
        _tabScrollOffsets[vm] = null;
        _tabActiveJournalIds[vm] = null;
        _tabEphemeralStrokes[vm] = [];

        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(ScriptureViewModel.Header))
                RefreshTabButtons();

            if (args.PropertyName == nameof(ScriptureViewModel.Header)
                || args.PropertyName == nameof(ScriptureViewModel.SelectedLookupBook)
                || args.PropertyName == nameof(ScriptureViewModel.SelectedLookupChapter)
                || args.PropertyName == nameof(ScriptureViewModel.SelectedLookupVerse))
            {
                if (!_isRestoringTabs)
                    RequestPersistOpenTabReferences();
            }
        };

        vm.PropertyChanged += handler;
        _tabHeaderHandlers[vm] = handler;

        RefreshTabButtons();

        if (makeActive)
            SelectTab(_tabs.Count - 1);

        if (!_isRestoringTabs)
            RequestPersistOpenTabReferences();
    }

    private async void SelectTab(int index)
    {
        if (index < 0 || index >= _tabs.Count || _primaryView == null)
            return;

        // Save ink and verse position for the tab we're leaving.
        if (_activeTabIndex >= 0 && _activeTabIndex < _tabs.Count)
        {
            var leavingVm = _tabs[_activeTabIndex];
            _tabInkStates[leavingVm] = _primaryView.CaptureInkState();

            // Save the current chapter:verse (determined by header sync from visible paragraphs)
            // rather than raw scroll Y, because virtualizing panels map the same Y to different
            // items after an ItemsSource change.
            _tabVersePositions[leavingVm] = (
                Math.Max(1, leavingVm.SelectedLookupChapter),
                Math.Max(1, leavingVm.SelectedLookupVerse));
            _appVM.AppendSyncDebugLog($"[Tab] Leaving tab {_activeTabIndex} \"{leavingVm.Header}\" — saved position {leavingVm.SelectedLookupChapter}:{leavingVm.SelectedLookupVerse}");
        }

        _activeTabIndex = index;
        var vm = _tabs[index];

        // Capture the target verse BEFORE setting DataContext — the MainView's scroll-driven
        // header sync will overwrite the VM's chapter/verse with the outgoing tab's values.
        var targetPos = _tabVersePositions.TryGetValue(vm, out var saved)
            ? saved
            : (Chapter: Math.Max(1, vm.SelectedLookupChapter), Verse: Math.Max(1, vm.SelectedLookupVerse));

        // Suppress scroll-driven header sync BEFORE changing DataContext — otherwise
        // the outgoing tab's scroll position gets written into the incoming VM.
        _primaryView.SuppressScrollEvents();

        _primaryView.DataContext = vm;

        // Clear strokes from the outgoing tab BEFORE restoring the snapshot so the snapshot
        // is visible immediately during the async chapter-load gap. (Previously LoadJournalStrokes
        // was called after RestoreInkState, wiping out the snapshot before it could be seen.)
        if (!_isRestoringTabs)
            _primaryView.LoadJournalStrokes([]);

        // Restore ink state and navigate to the saved verse position.
        _primaryView.RestoreInkState(_tabInkStates.TryGetValue(vm, out var inkState) ? inkState : null);
        // A tab without a journal must not inherit the previous tab's journal layout: ink saved there would be
        // anchored to the wrong paragraphs. (A journal tab applies its own layout below.)
        if (!_isRestoringTabs && _tabActiveJournalIds.GetValueOrDefault(vm) == null)
            _primaryView.SetJournalLayout(null, keepPosition: false);
        _appVM.AppendSyncDebugLog($"[Tab] Entering tab {index} \"{vm.Header}\" — navigating to {targetPos.Chapter}:{targetPos.Verse}");
        _ = _primaryView.NavigateToVerseAndUnsuppressAsync(targetPos.Chapter, targetPos.Verse);

        // Load journal strokes for incoming tab.
        // Skip during restore — RestoreTabsAndAuthAsync reloads after content and BookCode are ready.
        // OnChapterEnteredWindow uses ReplaceChapterStrokes, so snapshot strokes won't duplicate.
        if (!_isRestoringTabs)
        {
            var journalId = _tabActiveJournalIds.TryGetValue(vm, out var jid) ? jid : null;
            if (journalId != null)
            {
                var journal = await SharedSyncRuntime.Instance.JournalStore.GetJournalAsync(journalId);
                if (journal != null)
                {
                    _primaryView.SetActiveJournalName(journal.Name);
                    _primaryView.SetUnsavedBadgeVisible(false);
                    _primaryView.SetJournalLayout(journal.Layout);
                }
                else
                {
                    _primaryView.SetJournalLayout(null); // the journal no longer exists
                }
            }
            else
            {
                var ephemeral = _tabEphemeralStrokes.TryGetValue(vm, out var ep) ? ep : [];
                _primaryView.SetActiveJournalName(null);
                _primaryView.SetUnsavedBadgeVisible(ephemeral.Count > 0);
            }
        }

        RefreshTabButtons();
        if (!_isRestoringTabs)
            RequestPersistOpenTabReferences();
    }

    private void RefreshTabButtons()
    {
        if (_tabButtonsHost == null)
            return;

        _tabButtonsHost.Children.Clear();

        for (var i = 0; i < _tabs.Count; i++)
        {
            var vm = _tabs[i];

            var rotatedLabel = new LayoutTransformControl
            {
                LayoutTransform = new RotateTransform(-90),
                Child = new TextBlock
                {
                    Text = GetTabLabel(vm, i),
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                }
            };

            var button = new Button
            {
                Classes = { "passage-tab" },
                Tag = i,
                Content = rotatedLabel
            };

            button.Flyout = CreateTabFlyout(i);
            button.SetValue(InputElement.IsHoldingEnabledProperty, true);
            button.AddHandler(InputElement.HoldingEvent, OnTabButtonHolding);
            button.AddHandler(PointerPressedEvent, OnTabButtonRightClick);
            ToolTip.SetTip(button, vm.Header);

            if (i == _activeTabIndex)
                button.Classes.Add("selected");

            button.Click += OnTabButtonClick;
            _tabButtonsHost.Children.Add(button);
        }
    }

    private static string GetTabLabel(ScriptureViewModel vm, int index)
    {
        var header = vm.Header;
        if (string.IsNullOrWhiteSpace(header))
            return $"Tab {index + 1}";

        return header.Length <= 16 ? header : header[..16] + "...";
    }

    private void OnTabButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index }) return;
        SelectTab(index);
    }

    private void OnTabButtonHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState != HoldingState.Started) return;
        if (sender is not Button button) return;

        // Show the flyout
        button.Flyout?.ShowAt(button);
        e.Handled = true;

        // Suppress the next Click so lifting the finger doesn't dismiss the flyout
        // by navigating/re-rendering. We attach a one-shot handler.
        void SuppressClick(object? s, RoutedEventArgs args)
        {
            args.Handled = true;
            button.Click -= SuppressClick;
        }
        button.Click += SuppressClick;
    }

    private void OnTabButtonRightClick(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Button button) return;
        if (e.GetCurrentPoint(button).Properties.IsRightButtonPressed)
        {
            button.Flyout?.ShowAt(button);
            e.Handled = true;
        }
    }

    private void OnAddTabButtonClick(object? sender, RoutedEventArgs e)
    {
        AddTabInternal(new ScriptureViewModel(_appVM), makeActive: true);
    }

    // ── Sign-in overlay ───────────────────────────────────────────────────────

    private void TrackAuthState()
    {
        _authStateHandler = (_, args) =>
        {
            if (args.PropertyName == nameof(AppViewModel.IsAuthenticating) ||
                args.PropertyName == nameof(AppViewModel.IsAwaitingBrowserAuth))
                Dispatcher.UIThread.Post(UpdateSignInOverlayVisibility);
            if (args.PropertyName == nameof(AppViewModel.IsTabBarVisible))
                Dispatcher.UIThread.Post(() => UpdateTabBarVisibility());
            if (args.PropertyName == nameof(AppViewModel.IsDebugMode))
                Dispatcher.UIThread.Post(ApplyFpsOverlay);
        };

        _appVM.PropertyChanged += _authStateHandler;
        UpdateSignInOverlayVisibility();
    }

    /// <summary>
    /// Toggles Avalonia's built-in FPS overlay (RendererDiagnostics.DebugOverlays) with the
    /// existing debug-mode flag — no custom counter needed, this measures actual render-thread
    /// frame pacing. Called both from OnAttachedToVisualTree (covers "debug mode was already on
    /// from a previous session, but the view attached after IsDebugMode loaded from storage")
    /// and from the IsDebugMode PropertyChanged handler above (covers live toggling and "storage
    /// load completes after the view is already attached") — the two orderings race against
    /// each other depending on how fast RestoreTabsAndAuthAsync's storage read finishes.
    /// </summary>
    private void ApplyFpsOverlay()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        topLevel.RendererDiagnostics.DebugOverlays = _appVM.IsDebugMode
            ? RendererDebugOverlays.Fps
            : RendererDebugOverlays.None;
    }

    private void UpdateSignInOverlayVisibility()
    {
        var overlay = this.FindControl<Panel>("SignInProgressOverlay");
        if (overlay != null)
            overlay.IsVisible = _appVM.IsAuthenticating;

        bool awaitingBrowser = _appVM.IsAwaitingBrowserAuth;
        var statusText = this.FindControl<TextBlock>("SignInStatusText");
        if (statusText != null)
            statusText.Text = awaitingBrowser ? "Waiting for sign-in…" : "Loading...";
        var subText = this.FindControl<TextBlock>("SignInStatusSubText");
        if (subText != null)
            subText.IsVisible = awaitingBrowser;
        var reopenButton = this.FindControl<Button>("ReopenBrowserButton");
        if (reopenButton != null)
            reopenButton.IsVisible = awaitingBrowser;
    }

    private void OnCancelSignInButtonClick(object? sender, RoutedEventArgs e)
    {
        _appVM.CancelAuthentication();
    }

    private void OnReopenBrowserButtonClick(object? sender, RoutedEventArgs e)
    {
        _appVM.ReopenAuthBrowser();
    }

    // ── Startup re-sign-in prompt ─────────────────────────────────────────────

    private void OnStartupSignInAgainButtonClick(object? sender, RoutedEventArgs e)
    {
        this.FindControl<Button>("StartupSignInAgainButton")!.IsVisible = false;
        this.FindControl<Button>("StartupContinueWithoutSignInButton")!.IsVisible = false;
        this.FindControl<Button>("StartupReopenBrowserButton")!.IsVisible = true;
        _startupSignInPromptTcs?.TrySetResult(true);
    }

    private void OnStartupReopenBrowserButtonClick(object? sender, RoutedEventArgs e)
    {
        _appVM.ReopenAuthBrowser();
    }

    private void OnStartupContinueWithoutSignInButtonClick(object? sender, RoutedEventArgs e)
    {
        _startupSignInPromptTcs?.TrySetResult(false);
    }

    private Task<bool> ShowStartupReSignInPromptAsync(string detail)
    {
        UpdateStartupOverlay("Session expired", detail, 100);
        var progressBar = this.FindControl<ProgressBar>("StartupOverlayProgress");
        if (progressBar != null) progressBar.IsVisible = false;
        var panel = this.FindControl<StackPanel>("StartupReSignInPanel");
        if (panel != null) panel.IsVisible = true;
        _startupSignInPromptTcs = new TaskCompletionSource<bool>();
        return _startupSignInPromptTcs.Task;
    }

    private Flyout CreateTabFlyout(int tabIndex)
    {
        var moveUpButton = new Button
        {
            Content = "Move tab up",
            MinWidth = 120,
            IsEnabled = tabIndex > 0
        };

        var moveDownButton = new Button
        {
            Content = "Move tab down",
            MinWidth = 120,
            IsEnabled = tabIndex < _tabs.Count - 1
        };

        var duplicateButton = new Button
        {
            Content = "Duplicate tab",
            MinWidth = 120
        };

        var closeButton = new Button
        {
            Content = "Close tab",
            MinWidth = 120,
            IsEnabled = _tabs.Count > 1
        };

        var panel = new StackPanel
        {
            Spacing = 4,
            Children = { moveUpButton, moveDownButton, duplicateButton, closeButton }
        };

        var flyout = new Flyout
        {
            Placement = PlacementMode.Left,
            Content = panel
        };

        moveUpButton.Click += (_, _) =>
        {
            MoveTab(tabIndex, tabIndex - 1);
            flyout.Hide();
        };

        moveDownButton.Click += (_, _) =>
        {
            MoveTab(tabIndex, tabIndex + 1);
            flyout.Hide();
        };

        duplicateButton.Click += (_, _) =>
        {
            DuplicateTab(tabIndex);
            flyout.Hide();
        };

        closeButton.Click += (_, _) =>
        {
            CloseTab(tabIndex);
            flyout.Hide();
        };

        return flyout;
    }

    private void DuplicateTab(int index)
    {
        if (index < 0 || index >= _tabs.Count)
            return;

        var source = _tabs[index];
        var newVm = new ScriptureViewModel(_appVM);

        var state = new OpenTabReferenceState
        {
            TabIndex = _tabs.Count,
            Header = source.Header,
            BookCode = source.SelectedLookupBook?.Code ?? source.BookCode,
            Chapter = Math.Max(1, source.SelectedLookupChapter),
            Verse = Math.Max(1, source.SelectedLookupVerse)
        };

        ApplyPersistedTabReference(newVm, state);
        AddTabInternal(newVm, makeActive: true);
    }

    private void MoveTab(int fromIndex, int toIndex)
    {
        if (fromIndex == toIndex)
            return;
        if (fromIndex < 0 || fromIndex >= _tabs.Count)
            return;
        if (toIndex < 0 || toIndex >= _tabs.Count)
            return;

        // Swap the two tab entries and all associated per-tab state.
        (_tabs[fromIndex], _tabs[toIndex]) = (_tabs[toIndex], _tabs[fromIndex]);

        // Swap ink states.
        (_tabInkStates[_tabs[fromIndex]], _tabInkStates[_tabs[toIndex]])
            = (_tabInkStates[_tabs[toIndex]], _tabInkStates[_tabs[fromIndex]]);

        // Swap scroll offsets.
        (_tabScrollOffsets[_tabs[fromIndex]], _tabScrollOffsets[_tabs[toIndex]])
            = (_tabScrollOffsets[_tabs[toIndex]], _tabScrollOffsets[_tabs[fromIndex]]);

        // Swap saved verse positions (only if both keys exist).
        var fromHasPos = _tabVersePositions.TryGetValue(_tabs[fromIndex], out var fromPos);
        var toHasPos   = _tabVersePositions.TryGetValue(_tabs[toIndex],   out var toPos);
        if (fromHasPos) _tabVersePositions[_tabs[toIndex]]   = fromPos;
        else            _tabVersePositions.Remove(_tabs[toIndex]);
        if (toHasPos)   _tabVersePositions[_tabs[fromIndex]] = toPos;
        else            _tabVersePositions.Remove(_tabs[fromIndex]);

        // Keep the active index tracking the same VM.
        if (_activeTabIndex == fromIndex)
            _activeTabIndex = toIndex;
        else if (_activeTabIndex == toIndex)
            _activeTabIndex = fromIndex;

        RefreshTabButtons();
        if (!_isRestoringTabs)
            RequestPersistOpenTabReferences();
    }

    private void CloseTab(int index)
    {
        if (_tabs.Count <= 1 || index < 0 || index >= _tabs.Count)
            return;

        var vm = _tabs[index];
        if (_tabHeaderHandlers.TryGetValue(vm, out var handler))
        {
            vm.PropertyChanged -= handler;
            _tabHeaderHandlers.Remove(vm);
        }

        _tabInkStates.Remove(vm);
        _tabScrollOffsets.Remove(vm);
        _tabVersePositions.Remove(vm);
        _tabActiveJournalIds.Remove(vm);
        _tabEphemeralStrokes.Remove(vm);
        _tabs.RemoveAt(index);
        vm.Dispose();

        if (_activeTabIndex == index)
            _activeTabIndex = Math.Min(index, _tabs.Count - 1);
        else if (_activeTabIndex > index)
            _activeTabIndex--;

        if (_activeTabIndex < 0 && _tabs.Count > 0)
            _activeTabIndex = 0;

        if (_primaryView != null && _activeTabIndex >= 0 && _activeTabIndex < _tabs.Count)
        {
            var activeVm = _tabs[_activeTabIndex];
            _primaryView.SuppressScrollEvents();
            _primaryView.DataContext = activeVm;
            _primaryView.RestoreInkState(_tabInkStates.TryGetValue(activeVm, out var inkState) ? inkState : null);
            var pos = _tabVersePositions.TryGetValue(activeVm, out var saved)
                ? saved
                : (Chapter: Math.Max(1, activeVm.SelectedLookupChapter), Verse: Math.Max(1, activeVm.SelectedLookupVerse));
            _appVM.AppendSyncDebugLog($"[Tab] After close, activating tab {_activeTabIndex} \"{activeVm.Header}\" — navigating to {pos.Chapter}:{pos.Verse}");
            _ = _primaryView.NavigateToVerseAndUnsuppressAsync(pos.Chapter, pos.Verse);
        }

        RefreshTabButtons();
        if (!_isRestoringTabs)
            RequestPersistOpenTabReferences();
    }

    private async Task RestoreTabsAndAuthAsync()
    {
        _startupStopwatch.Restart();
        LogStartup("RestoreTabsAndAuthAsync started (StartupOverlay showing 'Preparing local data...')");

        // Load persisted debug mode state early so the overlay is visible during restore.
        await _appVM.LoadDebugModeFromStorageAsync();
        LogStartup("debug mode flag loaded");
        await _appVM.LoadTabBarVisibleFromStorageAsync();
        LogStartup("tab bar visibility flag loaded");
        await _appVM.LoadInfiniteScrollEnabledFromStorageAsync();

        // Load persisted theme and apply it.
        await _appVM.LoadThemeFromStorageAsync();
        var theme = Models.AppTheme.GetById(_appVM.SelectedThemeId);
        _primaryView?.ApplyTheme(theme);
        LogStartup("theme loaded and applied");

        // Loaded before the tabs, so the first chapter can be laid out in the chosen font.
        await _appVM.LoadReadingFontFromStorageAsync();
        await _appVM.LoadReadingTextSizeFromStorageAsync();
        LogStartup("reading font and text size loaded");

        var overlay = this.FindControl<Panel>("StartupOverlay");

        _isRestoringTabs = true;
        _appVM.SuppressReadingProgressSync = true;
        try
        {
            // Load installed translations and the active selection before any book load below.
            // Must stay inside the try so the finally still clears the startup overlay if it fails.
            await _appVM.LoadTranslationsFromStorageAsync();

            // 1. Restore tabs from local storage immediately — no auth or network needed.
            _appVM.AppendSyncDebugLog("[Tabs] Loading persisted tab references...");
            var (persistedTabs, persistedActiveIndex) = await _appVM.LoadPersistedOpenTabReferencesAsync();
            LogStartup($"persisted tab references loaded (count={persistedTabs.Count})");
            if (persistedTabs.Count > 0)
            {
                _appVM.AppendSyncDebugLog($"[Tabs] Found {persistedTabs.Count} persisted tab(s), active index={persistedActiveIndex}");

                foreach (var vm in _tabs)
                {
                    if (_tabHeaderHandlers.TryGetValue(vm, out var handler))
                        vm.PropertyChanged -= handler;

                    vm.Dispose();
                }

                _tabHeaderHandlers.Clear();
                _tabs.Clear();
                _tabInkStates.Clear();
                _activeTabIndex = -1;

                foreach (var state in persistedTabs.OrderBy(t => t.TabIndex))
                {
                    var vm = new ScriptureViewModel(_appVM);
                    ApplyPersistedTabReference(vm, state);
                    AddTabInternal(vm, makeActive: false);
                    // Restore journal ID (strokes load later when tab is selected via SelectTab)
                    if (!string.IsNullOrEmpty(state.ActiveJournalId))
                        _tabActiveJournalIds[vm] = state.ActiveJournalId;
                    _appVM.AppendSyncDebugLog($"[Tabs] Restored tab: \"{vm.Header}\" (book={state.BookCode}, ch={state.Chapter}, v={state.Verse})");
                }

                if (_tabs.Count > 0)
                    SelectTab(Math.Clamp(persistedActiveIndex, 0, _tabs.Count - 1));

                // Load Bible content for each restored tab. Active tab is awaited so
                // content is visible as soon as the overlay hides; background tabs
                // load concurrently without blocking.
                var activeIdx = Math.Clamp(persistedActiveIndex, 0, _tabs.Count - 1);
                var orderedStates = persistedTabs.OrderBy(t => t.TabIndex).ToList();
                _appVM.AppendSyncDebugLog($"[Tabs] Loading content for {_tabs.Count} tab(s), active={activeIdx}...");
                LogStartup($"starting book content load for {_tabs.Count} tab(s), active idx={activeIdx}");
                var contentTasks = _tabs
                    .Select((vm, i) =>
                    {
                        var code    = vm.SelectedLookupBook?.Code ?? "JHN";
                        var chapter = Math.Max(1, vm.SelectedLookupChapter);
                        var verse   = Math.Max(1, vm.SelectedLookupVerse);
                        var isActive = i == activeIdx;
                        var sw = Stopwatch.StartNew();
                        LogStartup($"  tab[{i}] ({code}) book load starting{(isActive ? " [ACTIVE]" : "")}");
                        return vm.TryLoadBookFromApiAsync(code, chapter, verse)
                            .ContinueWith(t =>
                            {
                                LogStartup($"  tab[{i}] ({code}) book load finished in {sw.ElapsedMilliseconds}ms{(isActive ? " [ACTIVE]" : "")} success={t.Result.Success}");
                                return t.Result;
                            }, TaskScheduler.Default);
                    })
                    .ToList();
                await contentTasks[activeIdx]; // active tab ready before overlay hides
                _appVM.AppendSyncDebugLog("[Tabs] Active tab content loaded");
                LogStartup("active tab content load awaited (see per-tab timing above for the actual cost)");

                // Wait for the first layout/render pass to complete before navigating.
                // On Android the virtualizing ListBox needs an extra dispatcher cycle after
                // content loads before ScrollIntoView can find realized items.
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                LogStartup("post-load layout/render dispatcher cycle complete");

                // Navigate to the persisted verse so the user lands where they left off.
                // Use the original persisted state values (not the VM, which may have been
                // reset by TryLoadBookFromApiAsync).
                var activeState = orderedStates[activeIdx];
                var ch = Math.Max(1, activeState.Chapter);
                var vs = Math.Max(1, activeState.Verse);
                if (_primaryView != null)
                {
                    _appVM.AppendSyncDebugLog($"[Tabs] Navigating active tab to {ch}:{vs}");
                    await _primaryView.NavigateToVerseAsync(ch, vs);
                    _appVM.AppendSyncDebugLog($"[Tabs] Navigation done, scroll Y={_primaryView.CaptureScrollOffset()?.ToString("F0") ?? "null"}");
                    LogStartup($"navigated to {ch}:{vs}");
                }

                // Reload journal strokes after content is loaded and navigation is complete.
                // SelectTab fires before content loads so scroll offset and BookCode may not
                // be ready; this second load runs when everything is stable and matches the
                // flyout-selection path exactly.
                var activeVm = _tabs[activeIdx];
                var activeJournalId = _tabActiveJournalIds.TryGetValue(activeVm, out var ajid) ? ajid : null;
                _appVM.AppendSyncDebugLog($"[Tabs] Journal restore — journalId={activeJournalId ?? "null"}, bookCode={activeVm.SelectedLookupBook?.Code ?? activeVm.BookCode}, chapter={activeVm.SelectedLookupChapter}");
                if (activeJournalId != null && _primaryView != null)
                {
                    var getJournalSw = Stopwatch.StartNew();
                    var activeJournal = await SharedSyncRuntime.Instance.JournalStore.GetJournalAsync(activeJournalId);
                    LogStartup($"GetJournalAsync finished in {getJournalSw.ElapsedMilliseconds}ms");
                    _appVM.AppendSyncDebugLog($"[Tabs] Journal lookup → {(activeJournal != null ? $"\"{activeJournal.Name}\"" : "null (not found in store)")}");
                    if (activeJournal != null)
                    {
                        _primaryView.SetActiveJournalName(activeJournal.Name);
                        _primaryView.SetUnsavedBadgeVisible(false);
                        var setLayoutSw = Stopwatch.StartNew();
                        _primaryView.SetJournalLayout(activeJournal.Layout);
                        LogStartup($"SetJournalLayout finished in {setLayoutSw.ElapsedMilliseconds}ms");
                        var journalSw = Stopwatch.StartNew();
                        await ReloadWindowedInkStrokesAsync();
                        _primaryView.SyncInkScrollOffset();
                        _appVM.AppendSyncDebugLog($"[Tabs] Journal strokes loaded and scroll synced");
                        LogStartup($"journal strokes reloaded in {journalSw.ElapsedMilliseconds}ms");
                    }
                }

                _ = Task.WhenAll(contentTasks); // background tabs continue
            }
            else
            {
                _appVM.AppendSyncDebugLog("[Tabs] No persisted tabs found, creating default (Genesis 1:1)");
                LogStartup("no persisted tabs — loading default GEN 1:1");
                var defaultVm = new ScriptureViewModel(_appVM);
                AddTabInternal(defaultVm, makeActive: true);
                var sw = Stopwatch.StartNew();
                await defaultVm.TryLoadBookFromApiAsync("GEN", 1, 1);
                LogStartup($"default book (GEN) load finished in {sw.ElapsedMilliseconds}ms");
            }

            // Tabs are visible — dismiss the overlay so the user sees the app immediately.
            _isRestoringTabs = false;
            if (overlay != null) overlay.IsVisible = false;
            LogStartup("StartupOverlay hidden — 'Preparing local data...' phase complete");

            // 2. Auth + Drive pull happen silently in the background.

            // Smooth UX on reopen: this uses cached OAuth token when available.
            await _appVM.TryAutoAuthenticateOnStartupAsync();
            LogStartup("silent auto-auth attempt finished (background, overlay already hidden)");

            // If silent auth failed but there was a previous session, offer to re-sign-in.
            if (!_appVM.IsAuthenticated && await _appVM.HasPreviousAuthenticationAsync())
            {
                // Re-surface the overlay only for the interactive re-sign-in prompt.
                if (overlay != null) overlay.IsVisible = true;
                LogStartup("re-showing overlay for interactive re-sign-in prompt");
                var shouldSignIn = await ShowStartupReSignInPromptAsync(
                    "Your previous sign-in has expired.");
                if (shouldSignIn)
                    await _appVM.AuthenticateAsync();
                LogStartup("re-sign-in flow finished");
            }

            if (_appVM.IsAuthenticated)
            {
                var pullResult = await _appVM.PullFromDriveAsync();
                LogStartup("Drive pull finished");
                if (pullResult.BibleReadingProgress != null
                    && _bibleReadingView?.DataContext is BibleReadingViewModel brVm)
                {
                    await brVm.ApplyRemoteSnapshotAsync(pullResult.BibleReadingProgress).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            // Always re-enable normal persistence tracking and hide the overlay,
            // even if we returned early or an exception occurred.
            _isRestoringTabs = false;
            _appVM.SuppressReadingProgressSync = false;
            if (overlay != null)
                overlay.IsVisible = false;
            LogStartup("RestoreTabsAndAuthAsync finished");
        }
    }

    private static void ApplyPersistedTabReference(ScriptureViewModel vm, OpenTabReferenceState state)
    {
        var book = vm.LookupBooks.FirstOrDefault(b =>
            string.Equals(b.Code, state.BookCode, StringComparison.OrdinalIgnoreCase));

        vm.RestoreLookupPosition(book, Math.Max(1, state.Chapter), Math.Max(1, state.Verse));

        if (!string.IsNullOrWhiteSpace(state.Header))
            vm.Header = state.Header;
    }

    private async Task PersistOpenTabReferencesAsync()
    {
        if (_tabs.Count == 0)
            return;

        var refs = new List<OpenTabReferenceState>(_tabs.Count);
        for (var i = 0; i < _tabs.Count; i++)
        {
            var vm = _tabs[i];
            refs.Add(new OpenTabReferenceState
            {
                TabIndex = i,
                Header = vm.Header,
                BookCode = vm.SelectedLookupBook?.Code ?? vm.BookCode,
                Chapter = Math.Max(1, vm.SelectedLookupChapter),
                Verse = Math.Max(1, vm.SelectedLookupVerse),
                ActiveJournalId = _tabActiveJournalIds.TryGetValue(vm, out var jid) ? jid : null
            });
        }

        var activeIndex = _activeTabIndex >= 0 ? _activeTabIndex : 0;
        var tabStateJson = JsonSerializer.Serialize(refs);
        if (tabStateJson == _lastPersistedTabStateJson && activeIndex == _lastPersistedActiveIndex)
            return;

        _appVM.AppendSyncDebugLog($"[Tabs] Persisting {refs.Count} tab(s), active={activeIndex}: {string.Join(", ", refs.Select(r => $"\"{r.Header}\" ({r.BookCode} {r.Chapter}:{r.Verse})"))}");
        await _appVM.PersistOpenTabReferencesAsync(refs, activeIndex);

        _lastPersistedTabStateJson = tabStateJson;
        _lastPersistedActiveIndex = activeIndex;
    }

    private void RequestPersistOpenTabReferences()
    {
        if (_persistTabsDisposed) return;

        _persistTabsCts?.Cancel();
        _persistTabsCts?.Dispose();

        _persistTabsCts = new CancellationTokenSource();
        var cancellationToken = _persistTabsCts.Token;

        _ = Task.Delay(TabStatePersistDebounceMilliseconds, cancellationToken).ContinueWith(async _ =>
        {
            if (!cancellationToken.IsCancellationRequested)
                await PersistOpenTabReferencesAsync();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ── Shutdown ──────────────────────────────────────────────────────────────

    public Task<bool> HasPendingLocalSyncChangesAsync() => _appVM.HasPendingLocalSyncChangesAsync();

    public Task ForcePersistTabsAsync() => PersistOpenTabReferencesAsync();

    public async Task ShutdownAsync(bool hasPendingLocalSyncChanges)
    {
        // Always persist tab state locally before exit.
        await PersistOpenTabReferencesAsync().ConfigureAwait(false);

        if (_appVM.IsAuthenticated && hasPendingLocalSyncChanges)
            await _appVM.ForceSyncAsync().ConfigureAwait(false);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (this.VisualRoot is Window window)
            window.PropertyChanged -= OnWindowPropertyChanged;

        _keyTopLevel?.RemoveHandler(KeyDownEvent, OnShellKeyDown);
        _keyTopLevel = null;

        SharedSyncRuntime.Instance.SyncCoordinator.SyncProgress -= OnSyncProgress;
        _appVM.BibleReadingProgressPulled -= OnBibleReadingProgressPulled;

        if (_authStateHandler != null)
            _appVM.PropertyChanged -= _authStateHandler;

        _appVM.Dispose();
        // Tab view models can still raise PropertyChanged after this point; RequestPersistOpenTabReferences
        // must not touch the source we are about to dispose.
        _persistTabsDisposed = true;
        _persistTabsCts?.Cancel();
        _persistTabsCts?.Dispose();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // Re-attached after a detach: the old source was disposed, so persistence starts from a fresh one.
        _persistTabsCts = null;

        // Listen on the TopLevel: with nothing focused, key events are raised there and never reach this view.
        _keyTopLevel = TopLevel.GetTopLevel(this);
        _keyTopLevel?.AddHandler(KeyDownEvent, OnShellKeyDown, RoutingStrategies.Tunnel);
        _persistTabsDisposed = false;

        if (this.VisualRoot is Window window)
        {
            window.PropertyChanged -= OnWindowPropertyChanged;  // unsubscribe first to prevent double-subscribe on reattach
            window.PropertyChanged += OnWindowPropertyChanged;
        }

        // Android's hardware/gesture back (and any platform "back navigation") arrives here.
        if (TopLevel.GetTopLevel(this) is { } topLevel)
        {
            topLevel.BackRequested -= OnBackRequested;
            topLevel.BackRequested += OnBackRequested;
        }

        ApplyFpsOverlay();
    }

    // Back dismisses the top-most transient layer instead of leaving the app. Left unhandled when nothing is
    // open, so the platform default (close/background the app) still applies.
    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (TryHandleBack())
            e.Handled = true;
    }

    private bool TryHandleBack()
    {
        // Top-most first (matches z-order: delete confirm 200, journals 100, reading view 25, then the panes).
        if (_deleteConfirmOverlay is { IsVisible: true })
        {
            _deleteConfirmTcs?.TrySetResult(false);
            HideDeleteConfirmOverlay();
            return true;
        }

        if (_journalFlyoutView is { IsVisible: true })
        {
            CloseJournalFlyout();
            return true;
        }

        if (_bibleReadingView is { IsVisible: true })
        {
            OnBibleReadingCloseRequested(null, EventArgs.Empty);
            return true;
        }

        if (_secondaryView is { IsVisible: true } && _secondaryView.TryHandleBack())
            return true;

        return _primaryView?.TryHandleBack() ?? false;
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty) return;
        var newState = e.NewValue as WindowState?;
        var oldState = e.OldValue as WindowState?;
        if (newState == WindowState.Minimized)
            AppLifecycleService.Instance.Suspend();
        else if (oldState == WindowState.Minimized)
            AppLifecycleService.Instance.Resume();
    }

    // ── Bible Reading overlay ─────────────────────────────────────────────────

    private void OnBibleReadingRequested(object? sender, EventArgs e)
    {
        if (_bibleReadingView == null) return;

        // Highlight the chapter currently viewed in the active tab
        if (_bibleReadingView.DataContext is BibleReadingViewModel brVm
            && _activeTabIndex >= 0 && _activeTabIndex < _tabs.Count)
        {
            var activeTab = _tabs[_activeTabIndex];
            var bookCode = activeTab.SelectedLookupBook?.Code ?? activeTab.BookCode;
            brVm.SetCurrentChapter(bookCode, activeTab.SelectedLookupChapter);
        }

        _bibleReadingView.IsVisible = true;
    }

    private void OnBibleReadingCloseRequested(object? sender, EventArgs e)
    {
        if (_bibleReadingView == null) return;
        _bibleReadingView.IsVisible = false;
    }

    private async void OnBibleReadingChapterNavigationRequested(object? sender, ChapterNavigationEventArgs e)
    {
        // Close the Bible Reading overlay
        if (_bibleReadingView != null)
            _bibleReadingView.IsVisible = false;

        // Navigate the active tab to the requested book and chapter
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count || _primaryView == null) return;
        var vm = _tabs[_activeTabIndex];
        var result = await vm.TryLoadBookFromApiAsync(e.BookCode, e.Chapter, 1);
        if (result.Success)
            await _primaryView.NavigateToVerseAsync(e.Chapter, 1);
    }

    /// <summary>
    /// Handles a cross-reference tap that targets a different book.
    /// Loads the target book (fetching from the API if needed) then navigates to the verse.
    /// </summary>
    private async void OnCrossReferenceNavigationRequested(
        object? sender, MyBibleApp.Controls.CrossRefClickedEventArgs e)
    {
        if (_primaryView == null) return;
        var newVm = new ScriptureViewModel(_appVM);
        AddTabInternal(newVm, makeActive: true);
        var result = await newVm.TryLoadBookFromApiAsync(e.BookCode, e.Chapter, e.Verse);
        if (result.Success)
            await _primaryView.NavigateToVerseAsync(e.Chapter, e.Verse);
    }

    // ── Journal flyout and stroke routing ─────────────────────────────────────

    private async void OnJournalFlyoutRequested(object? sender, EventArgs e)
    {
        if (_journalFlyoutView == null || _journalFlyoutVm == null) return;

        if (_journalFlyoutView.IsVisible)
        {
            CloseJournalFlyout();
            return;
        }

        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;
        var vm = _tabs[_activeTabIndex];

        _journalFlyoutVm.CurrentBookCode = vm.BookCode;
        _journalFlyoutVm.CurrentChapter = vm.SelectedLookupChapter;
        _journalFlyoutVm.ReadingFontLabel = _appVM.SelectedReadingFont.Label;
        _journalFlyoutVm.ReadingFontSize = _appVM.ReadingFontSize;
        _journalFlyoutVm.ReadingLineHeight = _appVM.ReadingLineHeight;
        _journalFlyoutVm.HasEphemeralStrokes = _tabEphemeralStrokes[vm].Count > 0;
        _journalFlyoutVm.SetActiveJournal(_tabActiveJournalIds.TryGetValue(vm, out var jid) ? jid : null);

        await _journalFlyoutVm.RefreshAsync();

        // Re-verify vm is still the active tab after async gap
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count || _tabs[_activeTabIndex] != vm) return;

        _journalFlyoutView.IsVisible = true;
        if (_journalFlyoutDismissOverlay != null) _journalFlyoutDismissOverlay.IsVisible = true;
        _primaryView?.SetJournalFlyoutOpen(true);
    }

    private void CloseJournalFlyout()
    {
        if (_journalFlyoutView != null) _journalFlyoutView.IsVisible = false;
        if (_journalFlyoutDismissOverlay != null) _journalFlyoutDismissOverlay.IsVisible = false;
        _primaryView?.SetJournalFlyoutOpen(false);
    }

    private async void OnJournalActivated(object? sender, string journalId)
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;
        var vm = _tabs[_activeTabIndex];

        _tabActiveJournalIds[vm] = journalId;
        _tabEphemeralStrokes[vm].Clear();

        var journal = await SharedSyncRuntime.Instance.JournalStore.GetJournalAsync(journalId);
        if (journal == null) return;

        // Re-verify vm is still the active tab after async gap
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count || _tabs[_activeTabIndex] != vm) return;

        // Re-verify vm is still the active tab after async gap
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count || _tabs[_activeTabIndex] != vm) return;

        // Route through AppViewModel so it stays the single reader/writer of the active
        // translation — writing TranslationManager directly would desync the VM's cached
        // value from disk and leave the Settings radio buttons stuck on the old selection.
        var journalTranslationId = TranslationManager.ResolveJournalTranslationId(journal.TranslationId);
        if (_appVM.ActiveTranslationId != journalTranslationId)
        {
            await _appVM.SetActiveTranslationIdAsync(journalTranslationId);
            var (success, error) = await vm.TryLoadBookFromApiAsync(journal.BookCode, journal.StartChapter, journal.StartVerse);
            if (!success)
                vm.Status = $"Could not load {journal.BookCode} online: {error}";
        }

        // Re-verify vm is still the active tab after async gap
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count || _tabs[_activeTabIndex] != vm) return;

        // Layout first: strokes are resolved against the paragraph list on screen when they load.
        _primaryView?.SetJournalLayout(journal.Layout);
        await ReloadWindowedInkStrokesAsync();
        _primaryView?.SetActiveJournalName(journal.Name);
        _primaryView?.SetUnsavedBadgeVisible(false);

        CloseJournalFlyout();
        RequestPersistOpenTabReferences();
    }

    private void OnJournalDeactivated(object? sender, EventArgs e)
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;
        var vm = _tabs[_activeTabIndex];

        _tabActiveJournalIds[vm] = null;
        _tabEphemeralStrokes[vm].Clear();
        _primaryView?.LoadJournalStrokes([]);
        _primaryView?.SetActiveJournalName(null);
        _primaryView?.SetUnsavedBadgeVisible(false);
        _primaryView?.SetJournalLayout(null);
        CloseJournalFlyout();
        RequestPersistOpenTabReferences();
    }

    private async void OnSaveAsJournalRequested(object? sender, EventArgs e)
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;
        var vm = _tabs[_activeTabIndex];

        var ephemeral = _tabEphemeralStrokes[vm].ToList();
        var name = $"Journal {DateTime.Now:MMM d, h:mm tt}";

        var activeTranslationId = await TranslationManager.Instance.GetActiveTranslationIdAsync();
        var request = new JournalCreateRequest
        {
            Name = name,
            TranslationId = activeTranslationId,
            TranslationVersionDate = "",
            ContentHash = "",
            BookCode = vm.BookCode,
            StartChapter = vm.SelectedLookupChapter,
            StartVerse = 1,
            EndChapter = vm.SelectedLookupChapter,
            EndVerse = 999,
            Layout = JournalLayout.ForNewJournal(_appVM.SelectedReadingFont.Label, _appVM.ReadingFontSize,
                _appVM.ReadingLineHeight)
        };
        var result = await SharedSyncRuntime.Instance.JournalStore.CreateJournalAsync(request);
        if (!result.IsSuccess) return;

        var journal = result.Value!;
        await SharedSyncRuntime.Instance.JournalStore.SaveAllInkStrokesAsync(journal.Id, ephemeral);

        _tabActiveJournalIds[vm] = journal.Id;
        _tabEphemeralStrokes[vm].Clear();

        _primaryView?.SetActiveJournalName(journal.Name);
        _primaryView?.SetUnsavedBadgeVisible(false);
        _primaryView?.SetJournalLayout(journal.Layout);
        if (_journalFlyoutView != null) _journalFlyoutView.IsVisible = false;
        RequestPersistOpenTabReferences();

        await SharedSyncRuntime.Instance.SyncCoordinator.EnqueueJournalSyncAsync();
    }

    private async void OnJournalDeleteRequested(object? sender, string journalId)
    {
        if (_journalFlyoutVm == null) return;
        var journal = _journalFlyoutVm.Journals.FirstOrDefault(j => j.Id == journalId);
        if (journal == null) return;

        if (_deleteConfirmMessage != null)
            _deleteConfirmMessage.Text = $"Delete \"{journal.Name}\"?";

        _deleteConfirmTcs = new TaskCompletionSource<bool>();
        if (_deleteConfirmOverlay != null) _deleteConfirmOverlay.IsVisible = true;

        var confirmed = await _deleteConfirmTcs.Task;
        if (confirmed)
            await _journalFlyoutVm.DeleteJournalAsync(journalId);
    }

    private void HideDeleteConfirmOverlay()
    {
        if (_deleteConfirmOverlay != null) _deleteConfirmOverlay.IsVisible = false;
        _deleteConfirmTcs = null;
    }

    private async void OnStrokeCompleted(object? sender, InkStrokeEventArgs e)
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;
        var vm = _tabs[_activeTabIndex];

        var stroke = new JournalInkStroke
        {
            Id                   = e.StrokeId,
            Points               = e.Points.Select(p => new StrokePoint(p.X, p.Y)).ToList(),
            Color                = $"#{e.Color.A:X2}{e.Color.R:X2}{e.Color.G:X2}{e.Color.B:X2}",
            StrokeWidth          = e.StrokeWidth,
            IsHighlight          = e.IsHighlight,
            BookCode             = vm.BookCode,
            ChapterNumber        = e.AnchorChapter > 0 ? e.AnchorChapter : vm.SelectedLookupChapter,
            AnchorChapter        = e.AnchorChapter,
            AnchorParagraphIndex = e.AnchorParagraphIndex,
            AnchorContentTop     = e.AnchorContentTop
        };

        var journalId = _tabActiveJournalIds.TryGetValue(vm, out var jid) ? jid : null;
        if (journalId != null)
        {
            await SharedSyncRuntime.Instance.JournalStore.AppendInkStrokeAsync(journalId, stroke);
            await SharedSyncRuntime.Instance.SyncCoordinator.EnqueueJournalSyncAsync();
        }
        else
        {
            _tabEphemeralStrokes[vm].Add(stroke);
            _primaryView?.SetUnsavedBadgeVisible(true);
        }
    }

    private async void OnStrokeRemoved(object? sender, InkStrokeRemovedEventArgs e)
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;
        var vm = _tabs[_activeTabIndex];

        var journalId = _tabActiveJournalIds.TryGetValue(vm, out var jid) ? jid : null;
        foreach (var (strokeId, chapter) in e.RemovedStrokes)
        {
            if (journalId != null)
            {
                // Use per-stroke chapter for correct bucket routing.
                var strokeChapter = chapter > 0 ? chapter : vm.SelectedLookupChapter;
                await SharedSyncRuntime.Instance.JournalStore.RemoveInkStrokeAsync(
                    journalId, strokeId, vm.BookCode, strokeChapter);
            }
            else
            {
                _tabEphemeralStrokes[vm].RemoveAll(s => s.Id == strokeId);
            }
        }

        if (journalId != null)
            await SharedSyncRuntime.Instance.SyncCoordinator.EnqueueJournalSyncAsync();
        else
            _primaryView?.SetUnsavedBadgeVisible(_tabEphemeralStrokes[vm].Count > 0);
    }

    // ── Chapter window events ─────────────────────────────────────────────────

    private async void OnChapterEnteredWindow(object? sender, int chapter)
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;

        // Cancel any in-flight load for this chapter (re-entry or stale load).
        if (_pendingChapterLoads.TryGetValue(chapter, out var stale))
        {
            stale.Cancel();
            stale.Dispose();
        }
        var cts = new CancellationTokenSource();
        _pendingChapterLoads[chapter] = cts;

        var vm = _tabs[_activeTabIndex];
        var journalId = _tabActiveJournalIds.TryGetValue(vm, out var jid) ? jid : null;
        var bookCode  = _primaryView?.CurrentBookCode ?? vm.BookCode;
        await OnChapterEnteredWindowAsync(chapter, journalId, bookCode, vm, cts.Token);

        if (_pendingChapterLoads.TryGetValue(chapter, out var current) && ReferenceEquals(current, cts))
            _pendingChapterLoads.Remove(chapter);
        cts.Dispose();
    }

    private async Task OnChapterEnteredWindowAsync(
        int chapter, string? journalId, string bookCode, ScriptureViewModel vm,
        CancellationToken ct = default)
    {
        IReadOnlyList<JournalInkStroke> strokes;

        if (journalId != null)
        {
            strokes = await SharedSyncRuntime.Instance.JournalStore
                .GetInkStrokesAsync(journalId, bookCode, chapter);
        }
        else
        {
            var ephemeral = _tabEphemeralStrokes.TryGetValue(vm, out var ep) ? ep : [];
            strokes = ephemeral
                .Where(s => s.BookCode == bookCode && s.ChapterNumber == chapter)
                .ToList();
        }

        // If the chapter exited the window while we were loading, discard the result.
        if (ct.IsCancellationRequested) return;

        // ReplaceChapterStrokes removes any existing strokes for this chapter before adding the
        // loaded ones. This handles the tab-switch case where RestoreInkState already placed
        // snapshot strokes; plain AppendChapterStrokes would duplicate them.
        _primaryView?.ReplaceChapterStrokes(chapter, strokes);
    }

    private void OnChapterExitedWindow(object? sender, int chapter)
    {
        // Cancel any in-flight stroke load for this chapter before removing strokes.
        if (_pendingChapterLoads.TryGetValue(chapter, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
            _pendingChapterLoads.Remove(chapter);
        }
        _primaryView?.RemoveChapterStrokes(chapter);
    }

    /// <summary>
    /// Reloads ink strokes for all chapters currently in the MainView window.
    /// Called when the active journal changes.
    /// </summary>
    private async Task ReloadWindowedInkStrokesAsync()
    {
        if (_primaryView == null || _activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;
        var vm = _tabs[_activeTabIndex];

        // Cancel all in-flight chapter loads before clearing and reloading.
        foreach (var cts in _pendingChapterLoads.Values) { cts.Cancel(); cts.Dispose(); }
        _pendingChapterLoads.Clear();

        _primaryView.LoadJournalStrokes([]);   // clear

        var journalId = _tabActiveJournalIds.TryGetValue(vm, out var jid) ? jid : null;
        var bookCode  = _primaryView.CurrentBookCode.Length > 0 ? _primaryView.CurrentBookCode : vm.BookCode;

        // Fire enter for each currently windowed chapter to reload strokes.
        for (var ch = _primaryView.WindowStart + 1; ch <= _primaryView.WindowEnd; ch++)
        {
            // Guard: if tab changed while we were awaiting, stop loading for the old tab.
            if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count || _tabs[_activeTabIndex] != vm)
                return;
            await OnChapterEnteredWindowAsync(ch, journalId, bookCode, vm);
        }
    }

    /// <summary>
    /// Reloads ink strokes after a sync pull, replacing each chapter atomically so strokes
    /// never flash blank between the clear and the async re-fill.
    /// </summary>
    private async Task SyncReloadWindowedInkStrokesAsync()
    {
        if (_primaryView == null || _activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;
        var vm = _tabs[_activeTabIndex];

        foreach (var cts in _pendingChapterLoads.Values) { cts.Cancel(); cts.Dispose(); }
        _pendingChapterLoads.Clear();

        var journalId = _tabActiveJournalIds.TryGetValue(vm, out var jid) ? jid : null;
        var bookCode  = _primaryView.CurrentBookCode.Length > 0 ? _primaryView.CurrentBookCode : vm.BookCode;

        for (var ch = _primaryView.WindowStart + 1; ch <= _primaryView.WindowEnd; ch++)
        {
            if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count || _tabs[_activeTabIndex] != vm)
                return;
            var strokes = journalId != null
                ? await SharedSyncRuntime.Instance.JournalStore.GetInkStrokesAsync(journalId, bookCode, ch)
                : (IReadOnlyList<JournalInkStroke>)[];
            _primaryView.ReplaceChapterStrokes(ch, strokes);
        }
    }

    // ── Keyboard scrolling ────────────────────────────────────────────────────

    // Tunnel phase: left to bubble, Avalonia's arrow-key focus navigation takes Up/Down first (with nothing focused it
    // jumps to the first toolbar button). Controls that need the arrows themselves are therefore skipped by hand.
    private void OnShellKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;

        if (e.Source is Visual source && !ReferenceEquals(source, sender))
        {
            // Focus outside the shell means a flyout or popup is open: leave the text behind it alone.
            if (!this.IsVisualAncestorOf(source)) return;

            // The paragraph list is the scripture itself, so it doesn't count as a list that wants the arrows.
            if (source.GetSelfAndVisualAncestors().Any(v =>
                    v is TextBox or RangeBase or SelectingItemsControl && ((Control)v).Name != "ParagraphList"))
                return;
        }

        if (_primaryView is not { IsVisible: true }) return;   // a debug tab is showing
        if (_bibleReadingView is { IsVisible: true } || _journalFlyoutView is { IsVisible: true } ||
            _deleteConfirmOverlay is { IsVisible: true } ||
            this.FindControl<Panel>("StartupOverlay") is { IsVisible: true } ||
            this.FindControl<Panel>("SignInProgressOverlay") is { IsVisible: true })
            return;

        var target = _isSplit && _secondaryPaneActive ? _secondaryView : _primaryView;
        e.Handled = target?.TryScrollByKey(e.Key) == true;
    }

    // ── Split management ──────────────────────────────────────────────────────

    private void OnSplitToggled(object? sender, bool turnOn)
    {
        if (_contentGrid == null || _paneSplitter == null || _secondaryView == null) return;

        _isSplit = turnOn;

        if (_isSplit)
        {
            _paneSplitter.IsVisible = true;
            _secondaryView.IsVisible = true;

            _isPortrait = IsPortrait();
            ApplySplitLayout(_isPortrait);
            ApplySplitSizing();
        }
        else
        {
            // Collapse both axes and restore element positions to column-mode defaults.
            _contentGrid.ColumnDefinitions[0].MinWidth = 120;
            _contentGrid.ColumnDefinitions[1].Width = new GridLength(0);
            _contentGrid.ColumnDefinitions[2].Width = new GridLength(0);
            _contentGrid.ColumnDefinitions[2].MinWidth = 0;
            _contentGrid.RowDefinitions[1].Height = new GridLength(0);
            _contentGrid.RowDefinitions[1].MinHeight = 0;
            _contentGrid.RowDefinitions[2].Height = new GridLength(0);
            _contentGrid.RowDefinitions[2].MinHeight = 0;
            Grid.SetRow(_paneSplitter, 0);  Grid.SetColumn(_paneSplitter, 1);
            Grid.SetRow(_secondaryView, 0); Grid.SetColumn(_secondaryView, 2);
            _paneSplitter.ResizeDirection = GridResizeDirection.Columns;
            _paneSplitter.IsVisible = false;
            _secondaryView.IsVisible = false;
        }

        // Keep both toggle buttons in sync.
        _primaryView?.SetSplitActive(_isSplit);
        _secondaryView?.SetSplitActive(_isSplit);
    }

    private void OnContentGridSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!_isSplit) return;

        var newPortrait = IsPortrait();
        if (newPortrait != _isPortrait)
        {
            var v = ++_orientationVersion;
            _ = Task.Delay(250).ContinueWith(_ =>
            {
                if (_orientationVersion != v) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_orientationVersion != v) return;
                    _isPortrait = IsPortrait();
                    ApplySplitLayout(_isPortrait);
                    ApplySplitSizing();
                });
            }, TaskScheduler.Default);
        }
        else
        {
            ApplySplitSizing();
        }
    }

    private void UpdateTabBarVisibility(double? width = null)
    {
        if (_tabBar == null) return;
        _tabBar.IsVisible = _appVM.IsTabBarVisible && (width ?? Bounds.Width) >= TabBarMinWidth;
    }

    private void OnShellSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateTabBarVisibility(e.NewSize.Width);
    }

    private bool IsPortrait() =>
        _contentGrid is { } g && g.Bounds.Height > g.Bounds.Width;

    private void ApplySplitLayout(bool portrait)
    {
        if (_contentGrid == null || _paneSplitter == null || _secondaryView == null) return;

        if (portrait)
        {
            // Stack views vertically (row split).
            _contentGrid.ColumnDefinitions[1].Width = new GridLength(0);
            _contentGrid.ColumnDefinitions[2].Width = new GridLength(0);
            _contentGrid.ColumnDefinitions[2].MinWidth = 0;

            _contentGrid.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
            _contentGrid.RowDefinitions[1].Height = new GridLength(SplitterWidth);
            _contentGrid.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);

            Grid.SetRow(_paneSplitter, 1);  Grid.SetColumn(_paneSplitter, 0);
            Grid.SetRow(_secondaryView, 2); Grid.SetColumn(_secondaryView, 0);

            _paneSplitter.ResizeDirection = GridResizeDirection.Rows;
            _paneSplitter.Margin = new Thickness(0, -SplitterHitReach);
            _paneSplitter.Padding = new Thickness(0, SplitterHitReach);
        }
        else
        {
            // Side-by-side views (column split).
            _contentGrid.RowDefinitions[1].Height = new GridLength(0);
            _contentGrid.RowDefinitions[1].MinHeight = 0;
            _contentGrid.RowDefinitions[2].Height = new GridLength(0);
            _contentGrid.RowDefinitions[2].MinHeight = 0;

            _contentGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            _contentGrid.ColumnDefinitions[1].Width = new GridLength(SplitterWidth);
            _contentGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);

            Grid.SetRow(_paneSplitter, 0);  Grid.SetColumn(_paneSplitter, 1);
            Grid.SetRow(_secondaryView, 0); Grid.SetColumn(_secondaryView, 2);

            _paneSplitter.ResizeDirection = GridResizeDirection.Columns;
            _paneSplitter.Margin = new Thickness(-SplitterHitReach, 0);
            _paneSplitter.Padding = new Thickness(SplitterHitReach, 0);
        }
    }

    private void ApplySplitSizing()
    {
        if (_contentGrid == null) return;

        if (_isPortrait)
        {
            var row0 = _contentGrid.RowDefinitions[0];
            var row2 = _contentGrid.RowDefinitions[2];
            var available = Math.Max(0, _contentGrid.Bounds.Height - SplitterWidth);
            var half = available / 2.0;
            var effectiveMin = Math.Min(PreferredPaneMinWidth, Math.Max(AbsolutePaneMinWidth, half));
            row0.MinHeight = effectiveMin;
            row2.MinHeight = effectiveMin;
        }
        else
        {
            var col0 = _contentGrid.ColumnDefinitions[0];
            var col2 = _contentGrid.ColumnDefinitions[2];
            var available = Math.Max(0, _contentGrid.Bounds.Width - SplitterWidth);
            var half = available / 2.0;
            var effectiveMin = Math.Min(PreferredPaneMinWidth, Math.Max(AbsolutePaneMinWidth, half));
            col0.MinWidth = effectiveMin;
            col2.MinWidth = effectiveMin;
        }
    }

    // ── Debug view handlers ───────────────────────────────────────────────────

    private void SetDebugSurface(bool showPointer, bool showDrawing, bool showSync, bool showThemeResources = false, bool showLocalStorage = false, bool showDebugLogs = false)
    {
        if (_primaryView is null || _debugPointerView is null || _debugDrawingView is null || _syncDebugView is null)
            return;

        bool showOverlay = showPointer || showDrawing || showSync || showThemeResources || showLocalStorage || showDebugLogs;
        _primaryView.IsVisible = !showOverlay;
        _debugPointerView.IsVisible = showPointer;
        _debugDrawingView.IsVisible = showDrawing;
        _syncDebugView.IsVisible = showSync;
        if (_themeResourcesDebugView != null)
            _themeResourcesDebugView.IsVisible = showThemeResources;
        if (_localStorageDebugView != null)
            _localStorageDebugView.IsVisible = showLocalStorage;
        if (_debugLogsView != null)
            _debugLogsView.IsVisible = showDebugLogs;
    }

    private async void OnDebugTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox picker) return;

        switch (picker.SelectedIndex)
        {
            case 1:
                SetDebugSurface(showPointer: true, showDrawing: false, showSync: false);
                break;
            case 2:
                SetDebugSurface(showPointer: false, showDrawing: true, showSync: false);
                break;
            case 3:
                SetDebugSurface(showPointer: false, showDrawing: false, showSync: true);
                await _appVM.RefreshSyncDebugDataAsync();
                break;
            case 4:
                SetDebugSurface(showPointer: false, showDrawing: false, showSync: false, showThemeResources: true);
                _themeResourcesDebugView?.Refresh();
                break;
            case 5:
                SetDebugSurface(showPointer: false, showDrawing: false, showSync: false, showLocalStorage: true);
                _ = _localStorageDebugView?.RefreshAsync();
                break;
            case 6:
                SetDebugSurface(showPointer: false, showDrawing: false, showSync: false, showDebugLogs: true);
                break;
            default:
                SetDebugSurface(showPointer: false, showDrawing: false, showSync: false);
                break;
        }
    }

    private void OnBibleReadingProgressPulled(object? sender, BibleReadingProgressSnapshot snapshot)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            if (_bibleReadingView?.DataContext is BibleReadingViewModel brVm)
                await brVm.ApplyRemoteSnapshotAsync(snapshot).ConfigureAwait(false);
        });
    }

    private void OnSyncProgress(object? sender, SyncProgressEventArgs e)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            var startupOverlay = this.FindControl<Panel>("StartupOverlay");
            if (startupOverlay?.IsVisible == true)
                UpdateStartupOverlay("Loading...", e.Message, e.Progress);

            if (e.IsCompleted && !e.IsError && e.JournalChanged)
                await SyncReloadWindowedInkStrokesAsync();
        });
    }

    private void UpdateStartupOverlay(string title, string detail, int progress)
    {
        var titleText = this.FindControl<TextBlock>("StartupOverlayMessage");
        var detailText = this.FindControl<TextBlock>("StartupOverlayDetail");
        var progressBar = this.FindControl<ProgressBar>("StartupOverlayProgress");

        if (titleText != null)
            titleText.Text = title;

        if (detailText != null)
            detailText.Text = string.IsNullOrWhiteSpace(detail) ? "Preparing local data..." : detail;

        if (progressBar != null)
        {
            progressBar.IsIndeterminate = progress <= 0 || progress >= 100;
            progressBar.Value = progress;
        }
    }
}
