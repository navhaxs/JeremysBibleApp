using System;
using System.Globalization;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using MyBibleApp.Helpers;
using MyBibleApp.Models;
using MyBibleApp.Services;
using MyBibleApp.Services.Sync;
using ReactiveUI;

namespace MyBibleApp.ViewModels;

public class AppViewModel : ViewModelBase, IDisposable
{
    private const string LocalTabStateKey = "LocalTabState";
    private const string DebugModeKey = "IsDebugMode";
    private const string TabBarVisibleKey = "IsTabBarVisible";
    private const string ThemeKey = "SelectedThemeId";
    private const string ReadingFontKey = "SelectedReadingFontId";
    private const string ReadingFontSizeKey = "ReadingFontSize";
    private const string ReadingLineSpacingKey = "ReadingLineSpacing";
    private const string InfiniteScrollEnabledKey = "IsInfiniteScrollEnabled";
    private const int DebugOverlayMaxLines = 12;

    private readonly ISyncCoordinator? _syncCoordinator;
    private readonly ISyncQueueManager? _syncQueueManager;
    private readonly IGoogleDriveSyncService? _googleDriveSyncService;
    private readonly IGoogleDriveAuthService? _googleDriveAuthService;
    private readonly ILocalStorageProvider? _localStorageProvider;

    private bool _isDebugMode;
    private bool _isTabBarVisible = true;
    private bool _isInfiniteScrollEnabled = true;
    private bool _isSyncing;
    private bool _isAuthenticated;
    private bool _isAuthenticating;
    private bool _isAwaitingBrowserAuth;
    private string? _currentUserEmail;
    private string _syncStatus = string.Empty;
    private DateTimeOffset? _lastUpToDateSyncAt;
    private DispatcherTimer? _syncStatusTimer;
    private EventHandler? _onLifecycleSuspended;
    private EventHandler? _onLifecycleResumed;
    private string _syncDebugData = string.Empty;
    private string _syncDebugLastUpdated = "Never";
    private IReadOnlyList<string> _syncDebugLogs = [];
    private IReadOnlyList<string> _debugLogOverlayLines = [];
    private readonly ObservableCollection<string> _debugLogOverlayItems = [];
    private readonly TranslationManager _translationManager = TranslationManager.Instance;
    private readonly UsxZipImportService _importService = new();
    private readonly ObservableCollection<TranslationListItem> _installedTranslations = [];
    private string _activeTranslationId = TranslationManager.BsbOnlineId;
    private PreparedTranslationImport? _pendingImport;
    private string _pendingImportDisplayName = string.Empty;
    private string _pendingImportSourceZipName = string.Empty;

    public AppViewModel()
    {
        try
        {
            var sharedSyncRuntime = SharedSyncRuntime.Instance;

            _googleDriveAuthService = sharedSyncRuntime.GoogleDriveAuthService;
            _googleDriveSyncService = sharedSyncRuntime.GoogleDriveSyncService;
            _syncQueueManager = sharedSyncRuntime.SyncQueueManager;
            _localStorageProvider = sharedSyncRuntime.LocalStorageProvider;
            _syncCoordinator = sharedSyncRuntime.SyncCoordinator;

            _syncCoordinator.SyncProgress += OnSyncProgress;
            _syncCoordinator.BibleReadingProgressSynced += OnBibleReadingProgressSynced;
            _googleDriveAuthService.AuthStateChanged += OnAuthStateChanged;
            IsAuthenticated = _googleDriveAuthService.IsAuthenticated;
            CurrentUserEmail = _googleDriveAuthService.CurrentUserEmail;

            SyncStatus = "Sync initialized";
            AppendSyncDebugLog("Sync services initialized.");

            _onLifecycleSuspended = (_, _) => StopSyncStatusTimer();
            _onLifecycleResumed = (_, _) =>
            {
                if (IsAuthenticated && _lastUpToDateSyncAt != null)
                    StartSyncStatusTimer();
            };
            AppLifecycleService.Instance.Suspended += _onLifecycleSuspended;
            AppLifecycleService.Instance.Resumed += _onLifecycleResumed;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to initialize sync: {ex.Message}");
            AppendSyncDebugLog($"Failed to initialize sync: {ex.Message}");
        }
    }

    // ── Debug Mode ───────────────────────────────────────────────────────────

    public bool IsDebugMode
    {
        get => _isDebugMode;
        set
        {
            var old = _isDebugMode;
            this.RaiseAndSetIfChanged(ref _isDebugMode, value);
            if (old != _isDebugMode)
                _ = PersistDebugModeAsync(_isDebugMode);
        }
    }

    private async Task PersistDebugModeAsync(bool value)
    {
        if (_localStorageProvider == null) return;
        try
        {
            await _localStorageProvider.SaveAsync(DebugModeKey, value ? "true" : "false").ConfigureAwait(false);
        }
        catch { /* best-effort */ }
    }

    public async Task LoadDebugModeFromStorageAsync()
    {
        if (_localStorageProvider == null) return;
        try
        {
            var stored = await _localStorageProvider.GetAsync(DebugModeKey).ConfigureAwait(false);
            if (string.Equals(stored, "true", StringComparison.OrdinalIgnoreCase))
                await Dispatcher.UIThread.InvokeAsync(() => _isDebugMode = true);
            this.RaisePropertyChanged(nameof(IsDebugMode));
        }
        catch { /* best-effort */ }
    }

    // ── Tab Bar Visible ──────────────────────────────────────────────────────

    public bool IsTabBarVisible
    {
        get => _isTabBarVisible;
        set
        {
            var old = _isTabBarVisible;
            this.RaiseAndSetIfChanged(ref _isTabBarVisible, value);
            if (old != _isTabBarVisible)
                _ = PersistTabBarVisibleAsync(_isTabBarVisible);
        }
    }

    private async Task PersistTabBarVisibleAsync(bool value)
    {
        if (_localStorageProvider == null) return;
        try
        {
            await _localStorageProvider.SaveAsync(TabBarVisibleKey, value ? "true" : "false").ConfigureAwait(false);
        }
        catch { /* best-effort */ }
    }

    public async Task LoadTabBarVisibleFromStorageAsync()
    {
        if (_localStorageProvider == null)
        {
            await Dispatcher.UIThread.InvokeAsync(() => this.RaisePropertyChanged(nameof(IsTabBarVisible)));
            return;
        }
        try
        {
            var stored = await _localStorageProvider.GetAsync(TabBarVisibleKey).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (string.Equals(stored, "false", StringComparison.OrdinalIgnoreCase))
                    _isTabBarVisible = false;
                this.RaisePropertyChanged(nameof(IsTabBarVisible));
            });
        }
        catch { /* best-effort */ }
    }

    // ── Infinite Scroll (cross-chapter continuous scrolling) ────────────────────

    public bool IsInfiniteScrollEnabled
    {
        get => _isInfiniteScrollEnabled;
        set
        {
            var old = _isInfiniteScrollEnabled;
            this.RaiseAndSetIfChanged(ref _isInfiniteScrollEnabled, value);
            if (old != _isInfiniteScrollEnabled)
                _ = PersistInfiniteScrollEnabledAsync(_isInfiniteScrollEnabled);
        }
    }

    private async Task PersistInfiniteScrollEnabledAsync(bool value)
    {
        if (_localStorageProvider == null) return;
        try
        {
            await _localStorageProvider.SaveAsync(InfiniteScrollEnabledKey, value ? "true" : "false").ConfigureAwait(false);
        }
        catch { /* best-effort */ }
    }

    public async Task LoadInfiniteScrollEnabledFromStorageAsync()
    {
        if (_localStorageProvider == null)
        {
            await Dispatcher.UIThread.InvokeAsync(() => this.RaisePropertyChanged(nameof(IsInfiniteScrollEnabled)));
            return;
        }
        try
        {
            var stored = await _localStorageProvider.GetAsync(InfiniteScrollEnabledKey).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (string.Equals(stored, "false", StringComparison.OrdinalIgnoreCase))
                    _isInfiniteScrollEnabled = false;
                this.RaisePropertyChanged(nameof(IsInfiniteScrollEnabled));
            });
        }
        catch { /* best-effort */ }
    }

    // ── Theme ────────────────────────────────────────────────────────────────

    private string _selectedThemeId = Models.AppTheme.LightWhite.Id;

    public string SelectedThemeId
    {
        get => _selectedThemeId;
        set
        {
            if (_selectedThemeId == value) return;
            this.RaiseAndSetIfChanged(ref _selectedThemeId, value);
            _ = PersistThemeAsync(value);
        }
    }

    private async Task PersistThemeAsync(string themeId)
    {
        if (_localStorageProvider == null) return;
        try
        {
            await _localStorageProvider.SaveAsync(ThemeKey, themeId).ConfigureAwait(false);
        }
        catch { /* best-effort */ }
    }

    public async Task LoadThemeFromStorageAsync()
    {
        if (_localStorageProvider == null) return;
        try
        {
            var stored = await _localStorageProvider.GetAsync(ThemeKey).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(stored))
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _selectedThemeId = stored;
                    this.RaisePropertyChanged(nameof(SelectedThemeId));
                });
        }
        catch { /* best-effort */ }
    }

    // ── Reading Font ─────────────────────────────────────────────────────────

    private string _selectedReadingFontId = Models.ReadingFont.Default.Id;

    public string SelectedReadingFontId
    {
        get => _selectedReadingFontId;
        set
        {
            if (_selectedReadingFontId == value) return;
            this.RaiseAndSetIfChanged(ref _selectedReadingFontId, value);
            this.RaisePropertyChanged(nameof(SelectedReadingFont));
            _ = PersistReadingFontAsync(value);
        }
    }

    public Models.ReadingFont SelectedReadingFont => Models.ReadingFont.GetById(_selectedReadingFontId);

    private async Task PersistReadingFontAsync(string fontId)
    {
        if (_localStorageProvider == null) return;
        try
        {
            await _localStorageProvider.SaveAsync(ReadingFontKey, fontId).ConfigureAwait(false);
        }
        catch { /* best-effort */ }
    }

    public async Task LoadReadingFontFromStorageAsync()
    {
        if (_localStorageProvider == null) return;
        try
        {
            var stored = await _localStorageProvider.GetAsync(ReadingFontKey).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(stored))
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _selectedReadingFontId = stored;
                    this.RaisePropertyChanged(nameof(SelectedReadingFontId));
                    this.RaisePropertyChanged(nameof(SelectedReadingFont));
                });
        }
        catch { /* best-effort */ }
    }

    // ── Reading text size and line spacing ───────────────────────────────────

    private double _readingFontSize = Models.ReadingTextSize.DefaultSize;
    private double _readingLineSpacing = Models.ReadingTextSize.DefaultSpacing;

    /// <summary>One of <see cref="Models.ReadingTextSize.Sizes"/>.</summary>
    public double ReadingFontSize
    {
        get => _readingFontSize;
        set
        {
            value = Models.ReadingTextSize.Nearest(Models.ReadingTextSize.Sizes, value);
            if (_readingFontSize == value) return;
            this.RaiseAndSetIfChanged(ref _readingFontSize, value);
            _ = PersistNumberAsync(ReadingFontSizeKey, value);
        }
    }

    /// <summary>One of <see cref="Models.ReadingTextSize.Spacings"/>.</summary>
    public double ReadingLineSpacing
    {
        get => _readingLineSpacing;
        set
        {
            value = Models.ReadingTextSize.Nearest(Models.ReadingTextSize.Spacings, value);
            if (_readingLineSpacing == value) return;
            this.RaiseAndSetIfChanged(ref _readingLineSpacing, value);
            _ = PersistNumberAsync(ReadingLineSpacingKey, value);
        }
    }

    public double ReadingLineHeight => Models.ReadingTextSize.LineHeight(_readingFontSize, _readingLineSpacing);

    private async Task PersistNumberAsync(string key, double value)
    {
        if (_localStorageProvider == null) return;
        try
        {
            await _localStorageProvider.SaveAsync(key, value.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        }
        catch { /* best-effort */ }
    }

    public async Task LoadReadingTextSizeFromStorageAsync()
    {
        if (_localStorageProvider == null) return;
        try
        {
            var size = await _localStorageProvider.GetAsync(ReadingFontSizeKey).ConfigureAwait(false);
            var spacing = await _localStorageProvider.GetAsync(ReadingLineSpacingKey).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (double.TryParse(size, CultureInfo.InvariantCulture, out var storedSize))
                {
                    _readingFontSize = Models.ReadingTextSize.Nearest(Models.ReadingTextSize.Sizes, storedSize);
                    this.RaisePropertyChanged(nameof(ReadingFontSize));
                }

                if (double.TryParse(spacing, CultureInfo.InvariantCulture, out var storedSpacing))
                {
                    _readingLineSpacing = Models.ReadingTextSize.Nearest(Models.ReadingTextSize.Spacings, storedSpacing);
                    this.RaisePropertyChanged(nameof(ReadingLineSpacing));
                }
            });
        }
        catch { /* best-effort */ }
    }

    // ── Translations ─────────────────────────────────────────────────────────

    public ObservableCollection<TranslationListItem> InstalledTranslations => _installedTranslations;

    public string ActiveTranslationId
    {
        get => _activeTranslationId;
        set
        {
            if (_activeTranslationId == value) return;
            this.RaiseAndSetIfChanged(ref _activeTranslationId, value);
            _ = _translationManager.SetActiveTranslationIdAsync(value);
        }
    }

    /// <summary>
    /// Updates <see cref="ActiveTranslationId"/> and awaits the underlying persistence call.
    /// Use this (rather than the <see cref="ActiveTranslationId"/> setter) from any call site
    /// that immediately depends on the new active translation being durably saved before it
    /// re-reads it — e.g. triggering a book reload right after switching translations. The
    /// property setter itself stays fire-and-forget so it remains usable from XAML/simple
    /// assignment sites that don't need to await the save.
    /// </summary>
    public async Task SetActiveTranslationIdAsync(string value)
    {
        if (_activeTranslationId == value) return;
        this.RaiseAndSetIfChanged(ref _activeTranslationId, value);
        await _translationManager.SetActiveTranslationIdAsync(value);
    }

    public bool HasPendingImportWarning => _pendingImport != null && _pendingImport.MissingBookCodes.Count > 0;

    public IReadOnlyList<string> PendingImportMissingBooks => _pendingImport?.MissingBookCodes ?? [];

    public async Task LoadTranslationsFromStorageAsync()
    {
        // Best-effort, like every sibling Load*FromStorageAsync: this runs during startup
        // restore (fire-and-forget), so a throw here would abort the caller before it can
        // clear the startup overlay. Fall back to BSB-online defaults instead.
        try
        {
            var storedActiveId = await _translationManager.GetActiveTranslationIdAsync();
            await RefreshTranslationsAsync();

            // Guard against a dangling active-translation id — the translation folder may
            // have been deleted (here or on another device) while the id stayed persisted.
            // Without this, every book load throws FileNotFoundException with no recovery,
            // and the bad id survives restart because it is read back unvalidated.
            var installedIds = await Dispatcher.UIThread.InvokeAsync(
                () => _installedTranslations.Select(t => t.Id).ToList());
            if (storedActiveId != TranslationManager.BsbOnlineId && !installedIds.Contains(storedActiveId))
            {
                storedActiveId = TranslationManager.BsbOnlineId;
                await _translationManager.SetActiveTranslationIdAsync(storedActiveId);
            }

            _activeTranslationId = storedActiveId;
            await Dispatcher.UIThread.InvokeAsync(() => this.RaisePropertyChanged(nameof(ActiveTranslationId)));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AppViewModel] LoadTranslationsFromStorageAsync failed: {ex.Message}");
            AppendSyncDebugLog($"LoadTranslationsFromStorageAsync error: {ex.Message}");
            _activeTranslationId = TranslationManager.BsbOnlineId;
            await Dispatcher.UIThread.InvokeAsync(() => this.RaisePropertyChanged(nameof(ActiveTranslationId)));
        }
    }

    public async Task RefreshTranslationsAsync()
    {
        var installed = await _translationManager.GetInstalledTranslationsAsync();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Preserve any in-progress rename edit (IsRenaming/PendingName) across the rebuild —
            // this method rebuilds the whole collection with brand-new TranslationListItem
            // instances even when called for an unrelated translation's delete/import/rename,
            // so without this, editing translation A's name while deleting translation B would
            // silently discard A's edit.
            var previousById = _installedTranslations.ToDictionary(item => item.Id);
            _installedTranslations.Clear();
            foreach (var t in installed)
            {
                var item = new TranslationListItem(t);
                if (previousById.TryGetValue(t.Id, out var previous) && previous.IsRenaming)
                {
                    item.PendingName = previous.PendingName;
                    item.IsRenaming = true;
                }
                _installedTranslations.Add(item);
            }
        });
    }

    public async Task<Result> PrepareTranslationImportAsync(string zipFilePath, string sourceZipName, string displayName)
    {
        // Discard any still-pending import before overwriting it — otherwise picking a second
        // ZIP (or closing Settings while the missing-books warning is up) leaks the first
        // import's staging directory under %TEMP%\MyBibleAppImport_* until reboot.
        CancelPendingImport();

        try
        {
            var canonicalCodes = BibleContentService.LoadBookCodesFromAsset().ToList();
            // ZIP decompression + XML parsing of every book (archives can be ~200MB) must not
            // run inline: this is called straight from a button click on the UI thread.
            var prepared = await Task.Run(() => _importService.PrepareImport(zipFilePath, canonicalCodes));

            _pendingImport = prepared;
            _pendingImportDisplayName = displayName;
            _pendingImportSourceZipName = sourceZipName;
            this.RaisePropertyChanged(nameof(HasPendingImportWarning));
            this.RaisePropertyChanged(nameof(PendingImportMissingBooks));

            if (prepared.MissingBookCodes.Count == 0)
                return await ConfirmPendingImportInternalAsync();

            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure($"Import failed: {ex.Message}");
        }
    }

    public Task<Result> ConfirmPendingImportAsync() => ConfirmPendingImportInternalAsync();

    private async Task<Result> ConfirmPendingImportInternalAsync()
    {
        if (_pendingImport == null) return Result.Failure("No pending import.");

        try
        {
            await _importService.CommitImportAsync(_pendingImport, _translationManager.GetTranslationsRootForCommit(), _pendingImportDisplayName, _pendingImportSourceZipName);
            ClearPendingImport();
            await RefreshTranslationsAsync();
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure($"Failed to finish import: {ex.Message}");
        }
    }

    public void CancelPendingImport()
    {
        if (_pendingImport == null) return;
        _importService.CancelImport(_pendingImport);
        ClearPendingImport();
    }

    private void ClearPendingImport()
    {
        _pendingImport = null;
        _pendingImportDisplayName = string.Empty;
        _pendingImportSourceZipName = string.Empty;
        this.RaisePropertyChanged(nameof(HasPendingImportWarning));
        this.RaisePropertyChanged(nameof(PendingImportMissingBooks));
    }

    public async Task<Result> DeleteTranslationAsync(string translationId)
    {
        var result = await _translationManager.DeleteTranslationAsync(translationId);
        if (result.IsSuccess)
        {
            if (ActiveTranslationId == translationId)
                ActiveTranslationId = TranslationManager.BsbOnlineId;
            await RefreshTranslationsAsync();
        }
        return result;
    }

    public async Task<Result> RenameTranslationAsync(string translationId, string newName)
    {
        var result = await _translationManager.RenameTranslationAsync(translationId, newName);
        if (result.IsSuccess)
            await RefreshTranslationsAsync();
        return result;
    }

    // ── Sync Status ──────────────────────────────────────────────────────────

    public bool IsSyncing
    {
        get => _isSyncing;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isSyncing, value);
            this.RaisePropertyChanged(nameof(CanForceSync));
        }
    }

    public string SyncStatus
    {
        get => _syncStatus;
        private set => this.RaiseAndSetIfChanged(ref _syncStatus, value);
    }

    public bool IsAuthenticated
    {
        get => _isAuthenticated;
        set
        {
            this.RaiseAndSetIfChanged(ref _isAuthenticated, value);
            this.RaisePropertyChanged(nameof(CanAuthenticate));
            this.RaisePropertyChanged(nameof(CanForceSync));
        }
    }

    public bool CanAuthenticate => !IsAuthenticated;

    public bool CanForceSync => IsAuthenticated && !IsSyncing;

    public bool IsAuthenticating
    {
        get => _isAuthenticating;
        private set => this.RaiseAndSetIfChanged(ref _isAuthenticating, value);
    }

    public bool IsAwaitingBrowserAuth
    {
        get => _isAwaitingBrowserAuth;
        private set => this.RaiseAndSetIfChanged(ref _isAwaitingBrowserAuth, value);
    }

    public string? CurrentUserEmail
    {
        get => _currentUserEmail;
        private set => this.RaiseAndSetIfChanged(ref _currentUserEmail, value);
    }

    // ── Debug Logs ───────────────────────────────────────────────────────────

    public IReadOnlyList<string> SyncDebugLogs
    {
        get => _syncDebugLogs;
        private set => this.RaiseAndSetIfChanged(ref _syncDebugLogs, value);
    }

    /// <summary>Records touch, fling and window events into <see cref="ScrollTrace"/> (Debug Logs tab).</summary>
    public bool ScrollTraceEnabled
    {
        get => ScrollTrace.Enabled;
        set
        {
            if (ScrollTrace.Enabled == value) return;
            ScrollTrace.Enabled = value;
            if (value)
                ScrollTrace.Add($"trace on platform={PlatformHelper.GetPlatformName()} layoutEngine={JournalLayout.CurrentVersion}");
            this.RaisePropertyChanged();
        }
    }

    public ObservableCollection<string> DebugLogOverlayItems => _debugLogOverlayItems;

    public IReadOnlyList<string> DebugLogOverlayLines
    {
        get => _debugLogOverlayLines;
        private set => this.RaiseAndSetIfChanged(ref _debugLogOverlayLines, value);
    }

    public string SyncDebugData
    {
        get => _syncDebugData;
        private set => this.RaiseAndSetIfChanged(ref _syncDebugData, value);
    }

    public string SyncDebugLastUpdated
    {
        get => _syncDebugLastUpdated;
        private set => this.RaiseAndSetIfChanged(ref _syncDebugLastUpdated, value);
    }

    // ── Reading Progress Sync Suppression ────────────────────────────────────

    public bool SuppressReadingProgressSync { get; set; }

    // ── Auth Methods ─────────────────────────────────────────────────────────

    public async Task<bool> AuthenticateAsync(string? code = null)
    {
        if (_syncCoordinator == null)
        {
            AppendSyncDebugLog("Authentication unavailable: sync services failed to initialize.");
            return false;
        }

        IsAuthenticating = true;
        IsAwaitingBrowserAuth = true;
        try
        {
            AppendSyncDebugLog($"[Auth] Starting authentication. Platform={PlatformHelper.GetPlatformName()}, IsAuthenticated={IsAuthenticated}, CanAuthenticate={CanAuthenticate}.");
            if (PlatformHelper.IsAndroid)
                AppendSyncDebugLog($"[Auth] Android: LaunchUri set={AndroidOAuthCallbackBridge.LaunchUri != null}.");
            AppendSyncDebugLog("Starting authentication... a browser window should open.");
            var success = await _syncCoordinator.AuthenticateAsync(code);
            IsAwaitingBrowserAuth = false;
            IsAuthenticated = success;
            AppendSyncDebugLog(success
                ? $"Authentication succeeded ({_googleDriveAuthService?.CurrentUserEmail ?? "user"})."
                : "Authentication did not complete.");
            await RefreshSyncDebugDataAsync();
            return success;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Authentication error: {ex.Message}");
            AppendSyncDebugLog($"Authentication error: {ex.Message}");
            IsAuthenticated = false;
            return false;
        }
        finally
        {
            IsAwaitingBrowserAuth = false;
            IsAuthenticating = false;
        }
    }

    public void CancelAuthentication()
    {
        _syncCoordinator?.CancelAuthentication();
    }

    public void ReopenAuthBrowser()
    {
        _syncCoordinator?.ReopenBrowser();
    }

    public async Task<bool> HasPreviousAuthenticationAsync()
    {
        if (_localStorageProvider == null) return false;
        try
        {
            var lastUser = await _localStorageProvider.GetAsync("LastAuthenticatedUser").ConfigureAwait(false);
            return !string.IsNullOrWhiteSpace(lastUser);
        }
        catch
        {
            return false;
        }
    }

    public async Task SyncAuthStateWithServiceAsync()
    {
        if (_googleDriveAuthService == null)
            return;

        var actuallyAuthenticated = _googleDriveAuthService.IsAuthenticated;
        if (IsAuthenticated != actuallyAuthenticated)
        {
            IsAuthenticated = actuallyAuthenticated;
            AppendSyncDebugLog($"Auth state synced: {(actuallyAuthenticated ? "Authenticated" : "Not authenticated")}");
        }
    }

    public async Task<bool> TryAutoAuthenticateOnStartupAsync()
    {
        if (_syncCoordinator == null || IsAuthenticated)
            return IsAuthenticated;

        try
        {
            var authenticated = await _syncCoordinator.TrySilentAuthAsync().ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => IsAuthenticated = authenticated);

            AppendSyncDebugLog(authenticated
                ? "Auto-authentication succeeded from cached credentials."
                : "Auto-authentication was not available.");

            await RefreshSyncDebugDataAsync().ConfigureAwait(false);
            return authenticated;
        }
        catch (Exception ex)
        {
            AppendSyncDebugLog($"Auto-authentication error: {ex.Message}");
            await Dispatcher.UIThread.InvokeAsync(() => IsAuthenticated = false);
            return false;
        }
    }

    public void SignOut()
    {
        if (_syncCoordinator != null && IsAuthenticated)
        {
            _syncCoordinator.SignOut();
            IsAuthenticated = false;
            AppendSyncDebugLog("Signed out from sync account.");
        }
    }

    // ── Sync Methods ─────────────────────────────────────────────────────────

    /// <summary>Raised when a force sync pull returns updated Bible reading progress for the UI to apply.</summary>
    public event EventHandler<BibleReadingProgressSnapshot>? BibleReadingProgressPulled;

    public void ForceSync()
    {
        _syncCoordinator?.ForceSync();
        AppendSyncDebugLog("Manual sync requested.");
        _ = RefreshSyncDebugDataAsync();
    }

    public async Task ForceSyncAsync()
    {
        if (_syncCoordinator == null || !IsAuthenticated)
            return;

        // General sync: pull from Drive + drain local queue.
        // BibleReadingProgressSynced event on the coordinator fires automatically when data is pulled.
        await _syncCoordinator.ForceSyncAsync().ConfigureAwait(false);

        // Explicit journal sync: push/pull journal data regardless of remote
        // timestamp so local journal changes are never left behind.
        await _syncCoordinator.SyncJournalDataAsync().ConfigureAwait(false);
    }

    public async Task SyncJournalNowAsync()
    {
        if (_syncCoordinator == null || !IsAuthenticated)
        {
            AppendSyncDebugLog("Cannot sync journal: not authenticated.");
            return;
        }
        AppendSyncDebugLog("Manual journal sync requested.");
        var result = await _syncCoordinator.SyncJournalDataAsync().ConfigureAwait(false);
        AppendSyncDebugLog(result.IsSuccess
            ? $"Journal sync succeeded ({result.ItemsSynced} item(s))."
            : $"Journal sync failed: {result.ErrorMessage}");
        await RefreshSyncDebugDataAsync().ConfigureAwait(false);
    }

    public async Task<bool> HasPendingLocalSyncChangesAsync()
    {
        if (!IsAuthenticated || _syncQueueManager == null)
            return false;

        try
        {
            var pendingCount = await _syncQueueManager.GetPendingCountAsync().ConfigureAwait(false);
            return pendingCount > 0;
        }
        catch (Exception ex)
        {
            AppendSyncDebugLog($"Failed to determine pending sync queue count: {ex.Message}");
            return false;
        }
    }

    public async Task<PullResult> PullFromDriveAsync()
    {
        if (_syncCoordinator == null || !IsAuthenticated)
            return PullResult.NoChanges();

        AppendSyncDebugLog("Pull from Drive requested.");
        return await _syncCoordinator.PullFromDriveAsync().ConfigureAwait(false);
    }

    public async Task SyncReadingProgressAsync(string bookCode, int chapter, int verse)
    {
        if (_syncCoordinator == null)
            return;

        await SyncAuthStateWithServiceAsync().ConfigureAwait(false);

        if (!IsAuthenticated)
            return;

        if (string.IsNullOrWhiteSpace(bookCode))
            return;

        var result = await _syncCoordinator.SyncReadingProgressAsync(
            bookCode,
            Math.Max(1, chapter),
            Math.Max(1, verse)
        ).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            AppendSyncDebugLog($"Failed to sync reading progress: {result.ErrorMessage}");
        }
    }

    // ── Tab Persistence ──────────────────────────────────────────────────────

    public async Task PersistOpenTabReferencesAsync(IReadOnlyList<OpenTabReferenceState> openTabs, int activeTabIndex)
    {
        try
        {
            if (_localStorageProvider == null)
                return;

            var state = new LocalTabStateData { Tabs = openTabs.ToList(), ActiveTabIndex = activeTabIndex };
            await _localStorageProvider.SaveObjectAsync(LocalTabStateKey, state).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppendSyncDebugLog($"PersistOpenTabReferencesAsync error: {ex.Message}");
        }
    }

    public async Task<(IReadOnlyList<OpenTabReferenceState> OpenTabs, int ActiveTabIndex)> LoadPersistedOpenTabReferencesAsync()
    {
        try
        {
            if (_localStorageProvider == null)
                return ([], 0);

            var state = await _localStorageProvider.GetObjectAsync<LocalTabStateData>(LocalTabStateKey).ConfigureAwait(false);

            if (state?.Tabs == null || state.Tabs.Count == 0)
                return ([], 0);

            var tabs = state.Tabs
                .Where(t => !string.IsNullOrWhiteSpace(t.BookCode) || !string.IsNullOrWhiteSpace(t.Header))
                .OrderBy(t => t.TabIndex)
                .ToList();

            if (tabs.Count == 0)
                return ([], 0);

            var activeIndex = Math.Clamp(state.ActiveTabIndex, 0, tabs.Count - 1);
            return (tabs, activeIndex);
        }
        catch (Exception ex)
        {
            AppendSyncDebugLog($"LoadPersistedOpenTabReferencesAsync error: {ex.Message}");
            return ([], 0);
        }
    }

    // ── Debug Data ───────────────────────────────────────────────────────────

    public async Task RefreshSyncDebugDataAsync()
    {
        var lines = new List<string>
        {
            $"Timestamp (UTC): {DateTime.UtcNow:O}",
            $"Platform: {PlatformHelper.GetPlatformName()}",
            $"Authenticated: {IsAuthenticated}",
            $"CanAuthenticate: {CanAuthenticate}",
            $"Is Syncing: {IsSyncing}",
            $"Status: {SyncStatus}"
        };

        if (_googleDriveAuthService != null)
        {
            lines.Add($"Current User: {_googleDriveAuthService.CurrentUserEmail ?? "(none)"}");
        }

        if (PlatformHelper.IsAndroid)
        {
            lines.Add($"Android LaunchUri set: {AndroidOAuthCallbackBridge.LaunchUri != null}");
        }

        if (_googleDriveSyncService != null)
        {
            var status = _googleDriveSyncService.CurrentStatus;
            lines.Add($"Last Sync Time: {status.LastSyncTime?.ToString("O") ?? "Never"}");
            lines.Add($"Pending Items: {status.PendingItemsCount}");
            lines.Add($"Progress: {status.ProgressPercentage}%");
        }

        if (_syncQueueManager != null)
        {
            try
            {
                var queueCount = await _syncQueueManager.GetPendingCountAsync().ConfigureAwait(false);
                lines.Add($"Queue (local pending): {queueCount}");
            }
            catch (Exception ex)
            {
                lines.Add($"Queue read error: {ex.Message}");
            }
        }

        if (_localStorageProvider != null)
        {
            try
            {
                var progressJson = await _localStorageProvider.GetAsync("CurrentReadingProgress").ConfigureAwait(false);
                var prefsJson = await _localStorageProvider.GetAsync("UserPreferences").ConfigureAwait(false);

                lines.Add("--- Local Sync Data ---");
                lines.Add($"CurrentReadingProgress: {(string.IsNullOrWhiteSpace(progressJson) ? "(empty)" : progressJson)}");
                lines.Add($"UserPreferences: {(string.IsNullOrWhiteSpace(prefsJson) ? "(empty)" : prefsJson)}");
            }
            catch (Exception ex)
            {
                lines.Add($"Local storage read error: {ex.Message}");
            }
        }

        if (_localStorageProvider != null)
        {
            try
            {
                var journalModTime = await _localStorageProvider.GetAsync("DriveModTime_journals.json").ConfigureAwait(false);
                var userDataModTime = await _localStorageProvider.GetAsync("DriveModTime_user_data.json").ConfigureAwait(false);
                lines.Add("--- Cached Drive Mod Times ---");
                lines.Add($"journals.json:   {(string.IsNullOrWhiteSpace(journalModTime) ? "(none)" : journalModTime)}");
                lines.Add($"user_data.json:  {(string.IsNullOrWhiteSpace(userDataModTime) ? "(none)" : userDataModTime)}");
            }
            catch (Exception ex)
            {
                lines.Add($"Cached mod time read error: {ex.Message}");
            }
        }

        if (_googleDriveSyncService != null && IsAuthenticated && !IsSyncing)
        {
            try
            {
                var remoteData = await _googleDriveSyncService.GetUserDataAsync().ConfigureAwait(false);
                var remoteAnnotations = await _googleDriveSyncService.GetAllAnnotationsAsync().ConfigureAwait(false);

                lines.Add("--- Remote Sync Data (Google Drive appDataFolder) ---");
                lines.Add($"Remote Reading Progress: {(remoteData?.ReadingProgress != null ? $"{remoteData.ReadingProgress.BookCode} {remoteData.ReadingProgress.Chapter}:{remoteData.ReadingProgress.Verse}" : "none")}");
                var brSnap = remoteData?.BibleReadingProgress;
                lines.Add($"Remote Bible Reading Progress: {(brSnap != null ? $"{brSnap.ReadChapters?.Values.Sum(v => v.Length) ?? 0} chapters read, LastModified {brSnap.LastModified:u}" : "none")}");
                lines.Add($"Remote Annotations Entries: {remoteAnnotations.Count}");
                lines.Add($"Remote Preferences Exists: {remoteData?.Preferences != null}");
            }
            catch (Exception ex)
            {
                lines.Add($"Remote read error: {ex.Message}");
            }

            try
            {
                var journalJson = IsSyncing ? null : await _googleDriveSyncService.GetJournalDataAsync().ConfigureAwait(false);
                if (!string.IsNullOrEmpty(journalJson))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(journalJson);
                    if (doc.RootElement.TryGetProperty("journals", out var arr)
                        && arr.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        lines.Add($"Remote Journals: {arr.GetArrayLength()} journal(s)  ({journalJson.Length:N0} bytes)");
                        var n = 0;
                        foreach (var j in arr.EnumerateArray())
                        {
                            if (n++ >= 3) break;
                            var hasMeta = j.TryGetProperty("metadata", out var meta);
                            var name = hasMeta && meta.TryGetProperty("name", out var np) ? np.GetString() ?? "?" : "?";
                            var modified = hasMeta && meta.TryGetProperty("lastModifiedUtc", out var mp) ? mp.GetString() ?? "?" : "?";
                            var shortName = name.Length > 28 ? name[..28] + "…" : name;
                            var shortMod = modified.Length > 20 ? modified[..20] : modified;
                            lines.Add($"  · \"{shortName}\"  {shortMod}");
                        }
                        if (arr.GetArrayLength() > 3)
                            lines.Add($"  … and {arr.GetArrayLength() - 3} more");
                    }
                    else
                    {
                        lines.Add($"Remote Journals: (non-standard format, {journalJson.Length:N0} bytes)");
                    }
                }
                else
                {
                    lines.Add("Remote Journals: (none on Drive)");
                }
            }
            catch (Exception ex)
            {
                lines.Add($"Remote journal read error: {ex.Message}");
            }
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            SyncDebugData = string.Join(Environment.NewLine, lines);
            SyncDebugLastUpdated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        });
    }

    public void ClearSyncDebugLogs()
    {
        SyncDebugLogs = [];
        AppendSyncDebugLog("Logs cleared.");
    }

    public async Task ClearRemoteDataAsync()
    {
        if (_googleDriveSyncService == null || !IsAuthenticated)
        {
            AppendSyncDebugLog("Cannot clear remote data: not authenticated.");
            return;
        }

        AppendSyncDebugLog("Clearing all remote data from Google Drive...");
        var success = await _googleDriveSyncService.ClearRemoteSyncDataAsync().ConfigureAwait(false);
        AppendSyncDebugLog(success
            ? "Remote data cleared successfully."
            : "Failed to clear remote data.");

        await RefreshSyncDebugDataAsync().ConfigureAwait(false);
    }

    public void AppendSyncDebugLog(string message)
    {
        var logs = SyncDebugLogs.ToList();
        var line = $"{DateTime.Now:HH:mm:ss} | {message}";
        logs.Add(line);

        const int maxLogEntries = 200;
        if (logs.Count > maxLogEntries)
            logs = logs.Skip(logs.Count - maxLogEntries).ToList();

        SyncDebugLogs = logs;
        DebugLogOverlayLines = logs.Count <= DebugOverlayMaxLines
            ? logs
            : logs.Skip(logs.Count - DebugOverlayMaxLines).ToList();

        // Add to observable overlay and schedule auto-removal after 6s (animation is 5s)
        Dispatcher.UIThread.Post(() =>
        {
            _debugLogOverlayItems.Add(line);
            while (_debugLogOverlayItems.Count > DebugOverlayMaxLines)
                _debugLogOverlayItems.RemoveAt(0);

            var capturedLine = line;
            DispatcherTimer.RunOnce(() =>
            {
                _debugLogOverlayItems.Remove(capturedLine);
            }, TimeSpan.FromSeconds(6));
        });
    }

    // ── Event Handlers ───────────────────────────────────────────────────────

    private void OnBibleReadingProgressSynced(object? sender, BibleReadingProgressSnapshot snapshot)
    {
        BibleReadingProgressPulled?.Invoke(this, snapshot);
    }

    private void OnSyncProgress(object? sender, SyncProgressEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            IsSyncing = e.IsSyncing;
            AppendSyncDebugLog($"[{e.Progress}%] {e.Message}");

            // Only refresh the full debug panel (which makes remote Drive calls) when sync
            // completes. Calling it on every progress event floods the thread pool with
            // concurrent network requests and causes ANR on Android.
            if (e.IsCompleted || e.IsError)
                _ = RefreshSyncDebugDataAsync();

            if (e.IsSyncing)
                StopSyncStatusTimer();

            if (e.IsCompleted && e.Message.Contains("up to date", StringComparison.OrdinalIgnoreCase))
            {
                _lastUpToDateSyncAt = DateTimeOffset.Now;
                SyncStatus = FormatUpToDateStatus();
                StartSyncStatusTimer();
            }
            else
            {
                SyncStatus = e.Message;
            }

            if (e.IsCompleted)
                System.Diagnostics.Debug.WriteLine("Sync completed.");
            else if (e.IsError)
                System.Diagnostics.Debug.WriteLine($"Sync error: {e.Message}");
        });
    }

    private string FormatUpToDateStatus()
    {
        if (_lastUpToDateSyncAt == null) return "Sync complete — up to date";
        var elapsed = DateTimeOffset.Now - _lastUpToDateSyncAt.Value;
        return elapsed.TotalMinutes < 1
            ? "Sync complete — up to date"
            : $"Sync complete — {(int)elapsed.TotalMinutes} min ago";
    }

    private void StartSyncStatusTimer()
    {
        if (_syncStatusTimer != null) return;
        _syncStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _syncStatusTimer.Tick += (_, _) => SyncStatus = FormatUpToDateStatus();
        _syncStatusTimer.Start();
    }

    private void StopSyncStatusTimer()
    {
        _syncStatusTimer?.Stop();
        _syncStatusTimer = null;
    }

    private void OnAuthStateChanged(bool isAuthenticated, string? userEmail)
    {
        Dispatcher.UIThread.Post(() =>
        {
            IsAuthenticated = isAuthenticated;
            CurrentUserEmail = isAuthenticated ? userEmail : null;
            _ = RefreshSyncDebugDataAsync();
        });
    }

    // ── Disposal ─────────────────────────────────────────────────────────────

    public void Dispose()
    {
        StopSyncStatusTimer();

        // Don't leave a staged import's temp directory behind if the app shuts down
        // while the missing-books confirmation is still pending.
        CancelPendingImport();

        if (_syncCoordinator != null)
        {
            _syncCoordinator.SyncProgress -= OnSyncProgress;
            _syncCoordinator.BibleReadingProgressSynced -= OnBibleReadingProgressSynced;
        }

        if (_googleDriveAuthService != null)
            _googleDriveAuthService.AuthStateChanged -= OnAuthStateChanged;

        if (_onLifecycleSuspended != null)
            AppLifecycleService.Instance.Suspended -= _onLifecycleSuspended;
        if (_onLifecycleResumed != null)
            AppLifecycleService.Instance.Resumed -= _onLifecycleResumed;
    }

    // ── Private Types ────────────────────────────────────────────────────────

    private sealed class LocalTabStateData
    {
        public List<OpenTabReferenceState> Tabs { get; set; } = [];
        public int ActiveTabIndex { get; set; }
    }
}
