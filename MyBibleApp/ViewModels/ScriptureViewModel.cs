using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Threading;
using MyBibleApp.Models;
using MyBibleApp.Services;
using ReactiveUI;

namespace MyBibleApp.ViewModels;

public class ScriptureViewModel : ViewModelBase, IDisposable
{
    private const string SampleUsxUri = "avares://MyBibleApp/Assets/usx/sample-jhn1.usx";
    private const string BooksJsonUri = "avares://MyBibleApp/Assets/books.json";
    private const string LastVerseJsonUri = "avares://MyBibleApp/Assets/last_verse.json";

    // Lookup metadata is identical for every VM — load once, share across all instances.
    private static readonly Lazy<LookupMetadataCache> SharedLookupMetadata =
        new(LoadLookupMetadataOnce, LazyThreadSafetyMode.ExecutionAndPublication);

    private sealed class LookupMetadataCache
    {
        public IReadOnlyList<ScriptureLookupBook> Books { get; init; } = [];
        public Dictionary<string, int[]> ChapterVerseIndex { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly IBookNameProvider _bookNameProvider;
    private readonly BibleContentService _bibleContent;
    private readonly Dictionary<string, int[]> _chapterVerseIndex;

    private string _header = string.Empty;
    private string _bookTitle = string.Empty;
    private string _bookCode = string.Empty;
    private string _status = string.Empty;
    private IReadOnlyList<BibleParagraph> _paragraphs = [];
    private IReadOnlyList<BibleParagraph> _introLayoutParagraphs = [];
    private IReadOnlyList<BibleParagraph> _typographyParagraphs = [];

    private IReadOnlyList<ScriptureLookupBook> _lookupBooks = [];
    private IReadOnlyList<int> _lookupChapters = [];
    private IReadOnlyList<int> _lookupVerses = [];
    private ScriptureLookupBook? _selectedLookupBook;
    private int _selectedLookupChapter = 1;
    private int _selectedLookupVerse = 1;
    private bool _preserveVerseOnChapterRefresh;
    private bool _preserveChapterOnBookChange;

    private CancellationTokenSource? _readingProgressSyncCts;
    private CancellationTokenSource? _sampleLoadCts;

    public AppViewModel AppVM { get; }

    public ScriptureViewModel(AppViewModel appVM)
    {
        AppVM = appVM;
        _bookNameProvider = new JsonBookNameProvider(BooksJsonUri);
        _bibleContent = BibleContentService.Instance;

        // Apply from static cache — no file I/O on UI thread after first VM.
        var cache = SharedLookupMetadata.Value;
        _chapterVerseIndex = cache.ChapterVerseIndex;
        LookupBooks = cache.Books;

        // Load sample content on a thread pool thread so the UI thread is never blocked.
        // Cancelled as soon as real content begins loading (TryLoadBookFromApiAsync).
        _sampleLoadCts = new CancellationTokenSource();
        var ct = _sampleLoadCts.Token;
        _ = Task.Run(() =>
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                var loader = new UsxBibleAssetLoader(new UsxBibleParser());
                var book = loader.LoadFromAsset(SampleUsxUri);
                if (ct.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!ct.IsCancellationRequested)
                        ApplyLoadedBook(book, "Loaded from local USX asset.", 1, 1);
                });
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() =>
                {
                    Header = "Bible content unavailable";
                    Status = $"Failed to load USX asset: {ex.Message}";
                    SetParagraphs([], [], []);
                });
            }
        }, ct);
    }

    // ── Passage State ────────────────────────────────────────────────────────

    public string Header
    {
        get => _header;
        set => this.RaiseAndSetIfChanged(ref _header, value);
    }

    public string BookTitle => _bookTitle;

    public string BookCode => _bookCode;

    public string Status
    {
        get => _status;
        set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    public IReadOnlyList<BibleParagraph> Paragraphs
    {
        get => _paragraphs;
        private set => this.RaiseAndSetIfChanged(ref _paragraphs, value);
    }

    /// <summary>The paragraphs to display under the given layout engine version.</summary>
    public IReadOnlyList<BibleParagraph> ParagraphsFor(int layoutEngineVersion) => layoutEngineVersion switch
    {
        >= JournalLayout.TypographyVersion => _typographyParagraphs,
        >= JournalLayout.FrontMatterVersion => _introLayoutParagraphs,
        _ => _paragraphs
    };

    private void SetParagraphs(IReadOnlyList<BibleParagraph> paragraphs, IReadOnlyList<BibleParagraph> introLayoutParagraphs,
        IReadOnlyList<BibleParagraph> typographyParagraphs)
    {
        // Paragraphs last: its change notification must see all three.
        _introLayoutParagraphs = introLayoutParagraphs;
        _typographyParagraphs = typographyParagraphs;
        Paragraphs = paragraphs;
    }

    // ── Chapter/Verse Navigation ─────────────────────────────────────────────

    public bool CanGoToPreviousChapter => _selectedLookupChapter > 1;

    public bool CanGoToNextChapter =>
        _lookupChapters.Count > 0 && _selectedLookupChapter < _lookupChapters[^1];

    public void GoToPreviousChapter()
    {
        if (CanGoToPreviousChapter)
            SelectedLookupChapter--;
    }

    public void GoToNextChapter()
    {
        if (CanGoToNextChapter)
            SelectedLookupChapter++;
    }

    // ── Lookup State ─────────────────────────────────────────────────────────

    public IReadOnlyList<ScriptureLookupBook> LookupBooks
    {
        get => _lookupBooks;
        private set => this.RaiseAndSetIfChanged(ref _lookupBooks, value);
    }

    public IReadOnlyList<int> LookupChapters
    {
        get => _lookupChapters;
        private set
        {
            this.RaiseAndSetIfChanged(ref _lookupChapters, value);
            this.RaisePropertyChanged(nameof(CanGoToNextChapter));
        }
    }

    public IReadOnlyList<int> LookupVerses
    {
        get => _lookupVerses;
        private set => this.RaiseAndSetIfChanged(ref _lookupVerses, value);
    }

    public ScriptureLookupBook? SelectedLookupBook
    {
        get => _selectedLookupBook;
        set
        {
            // One-shot flag: consume it up front so it can never outlive this call, even when
            // the book is unchanged and we return early (a stale flag used to make the *next*
            // genuine book change wrongly keep the old chapter).
            var preserveChapter = _preserveChapterOnBookChange;
            _preserveChapterOnBookChange = false;

            if (Equals(_selectedLookupBook, value))
                return;

            this.RaiseAndSetIfChanged(ref _selectedLookupBook, value);
            this.RaisePropertyChanged(nameof(LookupSelectionText));
            if (value == null)
                return;

            Dispatcher.UIThread.Post(() =>
            {
                if (!Equals(_selectedLookupBook, value))
                    return;

                var chapterCount = GetChapterCount(value.Code);
                LookupChapters = Enumerable.Range(1, chapterCount).ToArray();

                if (preserveChapter)
                {
                    // Restoring a position: keep chapter/verse, just make them valid for this book.
                    if (_selectedLookupChapter > chapterCount)
                        SelectedLookupChapter = chapterCount;
                    ReassertChapterSelection();
                    RefreshVerses(resetToFirstVerse: false);
                    return;
                }

                SelectedLookupChapter = 1;
                ReassertChapterSelection();
                // The chapter setter is a no-op when the chapter was already 1, so it can't be
                // relied on to rebuild the verse list or reset the verse — a new book must
                // always start at verse 1 with that book's own verse count.
                RefreshVerses(resetToFirstVerse: true);
            });
        }
    }

    public int SelectedLookupChapter
    {
        get => _selectedLookupChapter;
        set
        {
            // One-shot flag, consumed up front (see SelectedLookupBook): when the chapter is
            // unchanged we return early, and a flag left set would make the user's next manual
            // chapter pick keep the old verse instead of resetting to 1.
            var preserveVerse = _preserveVerseOnChapterRefresh;
            _preserveVerseOnChapterRefresh = false;

            if (_selectedLookupChapter == value)
                return;

            this.RaiseAndSetIfChanged(ref _selectedLookupChapter, value);
            this.RaisePropertyChanged(nameof(LookupSelectionText));
            this.RaisePropertyChanged(nameof(CanGoToPreviousChapter));
            this.RaisePropertyChanged(nameof(CanGoToNextChapter));
            DebounceReadingProgressSync();

            if (preserveVerse)
            {
                RefreshVerses(resetToFirstVerse: false);
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (_selectedLookupChapter != value)
                    return;
                RefreshVerses(resetToFirstVerse: true);
            });
        }
    }

    public int SelectedLookupVerse
    {
        get => _selectedLookupVerse;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedLookupVerse, value);
            this.RaisePropertyChanged(nameof(LookupSelectionText));
            DebounceReadingProgressSync();
        }
    }

    /// <summary>"John 3:16" for the picker's headline; reflects the pending (not yet applied) selection.</summary>
    public string LookupSelectionText =>
        _selectedLookupBook == null ? "" : $"{_selectedLookupBook.Name} {_selectedLookupChapter}:{_selectedLookupVerse}";

    // ── Position Management ──────────────────────────────────────────────────

    public void UpdateLookupFromReaderProgress(int chapter, int verse)
    {
        _preserveVerseOnChapterRefresh = true;
        SelectedLookupChapter = Math.Max(1, chapter);
        SelectedLookupVerse = ClampVerse(verse);
    }

    /// <summary>
    /// Atomically sets book + chapter + verse for tab restore.
    /// Prevents the deferred chapter-reset (triggered by book change) from
    /// clobbering the chapter we're restoring.
    /// </summary>
    public void RestoreLookupPosition(ScriptureLookupBook? book, int chapter, int verse)
    {
        if (book != null)
            _preserveChapterOnBookChange = true;
        SelectedLookupBook = book;
        _preserveVerseOnChapterRefresh = true;
        SelectedLookupChapter = Math.Max(1, chapter);
        SelectedLookupVerse = ClampVerse(verse);
    }

    // ── Book Loading ─────────────────────────────────────────────────────────

    public async Task<(bool Success, string? Error)> TryLoadBookFromApiAsync(string bookCode, int chapter, int verse)
    {
        // Cancel the background sample load so it can't overwrite real content.
        _sampleLoadCts?.Cancel();
        _sampleLoadCts?.Dispose();
        _sampleLoadCts = null;

        try
        {
            var translationId = await TranslationManager.Instance.GetActiveTranslationIdAsync().ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
                AppVM.AppendSyncDebugLog($"[ScriptureVM] Loading '{bookCode}' ch{chapter}:{verse} from translation '{translationId}'."));

            var book = await _bibleContent.LoadBookAsync(bookCode, translationId).ConfigureAwait(false);

            Dispatcher.UIThread.Post(() =>
                AppVM.AppendSyncDebugLog($"[ScriptureVM] Loaded '{book.Code}' \"{book.Title}\": {book.Paragraphs.Count} paragraphs, {book.VerseCount} verses."));

            var sourceStatus = translationId == TranslationManager.BsbOnlineId
                ? "Loaded from fetch.bible API."
                : "Loaded from imported translation.";

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ApplyLoadedBook(book, sourceStatus, chapter, verse);
                AppVM.AppendSyncDebugLog($"[ScriptureVM] Applied '{book.Code}': ViewModel now holds {Paragraphs.Count} paragraphs, header \"{Header}\".");
            });

            return (true, null);
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
                AppVM.AppendSyncDebugLog($"[ScriptureVM] Load FAILED for '{bookCode}': {ex.GetType().Name}: {ex.Message}"));
            return (false, ex.Message);
        }
    }

    // ── Disposal ─────────────────────────────────────────────────────────────

    public void Dispose()
    {
        _sampleLoadCts?.Cancel();
        _sampleLoadCts?.Dispose();
        _sampleLoadCts = null;
        _readingProgressSyncCts?.Cancel();
        _readingProgressSyncCts?.Dispose();
    }

    // ── Private Helpers ──────────────────────────────────────────────────────

    private void ApplyLoadedBook(BibleBook book, string sourceStatus, int initialSelectionChapter, int initialSelectionVerse)
    {
        _bookCode = book.Code;
        _bookTitle = _bookNameProvider.GetEnglishName(book.Code);

        // The title above the first chapter is the name the picker uses, not the translation's own.
        var typography = book.TypographyParagraphs
            .Select(p => p.Kind == TypographyKind.BookTitle ? p with { Text = _bookTitle } : p)
            .ToList();
        SetParagraphs(book.Paragraphs, book.IntroLayoutParagraphs, typography);
        Status = $"Loaded {book.VerseCount} verses across {book.Paragraphs.Count} paragraphs. {sourceStatus}";

        var initialBook = _lookupBooks.FirstOrDefault(b =>
            string.Equals(b.Code, _bookCode, StringComparison.OrdinalIgnoreCase));

        if (initialBook != null)
            _preserveChapterOnBookChange = true;

        if (initialBook != null)
            SelectedLookupBook = initialBook;
        else if (_lookupBooks.Count > 0)
            SelectedLookupBook = _lookupBooks[0];

        SelectedLookupChapter = Math.Max(1, initialSelectionChapter);
        SelectedLookupVerse = ClampVerse(initialSelectionVerse);
        Header = $"{_bookTitle} {SelectedLookupChapter}:{SelectedLookupVerse}";
    }

    private void RefreshVerses(bool resetToFirstVerse)
    {
        var code = _selectedLookupBook?.Code;
        if (string.IsNullOrWhiteSpace(code))
        {
            LookupVerses = [];
            return;
        }

        var verseCount = GetVerseCount(code, _selectedLookupChapter);
        LookupVerses = Enumerable.Range(1, verseCount).ToArray();

        if (resetToFirstVerse || _selectedLookupVerse < 1 || _selectedLookupVerse > verseCount)
            SelectedLookupVerse = 1;

        // Same as ReassertChapterSelection: a replaced verse list drops the ListBox's selection.
        this.RaisePropertyChanged(nameof(SelectedLookupVerse));
    }

    // Replacing LookupChapters makes the picker's ListBox drop its selection. When the selected chapter's
    // value didn't change (e.g. 1 -> 1 on a new book) its setter is a no-op and raises nothing, so the
    // ListBox would stay empty even though the chapter is selected. Re-raising makes the binding re-select it.
    private void ReassertChapterSelection() => this.RaisePropertyChanged(nameof(SelectedLookupChapter));

    // A restored/reader-reported verse can exceed the chapter's real verse count (stale saved
    // position, different versification); keep it inside the list the picker actually shows.
    private int ClampVerse(int verse)
    {
        var code = _selectedLookupBook?.Code;
        var max = string.IsNullOrWhiteSpace(code) ? int.MaxValue : GetVerseCount(code, _selectedLookupChapter);
        return Math.Clamp(verse, 1, max);
    }

    private int GetChapterCount(string code)
    {
        return _chapterVerseIndex.TryGetValue(code, out var versesByChapter)
            ? Math.Max(1, versesByChapter.Length)
            : 1;
    }

    private int GetVerseCount(string code, int chapter)
    {
        if (!_chapterVerseIndex.TryGetValue(code, out var versesByChapter) || versesByChapter.Length == 0)
            return 1;

        var chapterIndex = Math.Clamp(chapter - 1, 0, versesByChapter.Length - 1);
        return Math.Max(1, versesByChapter[chapterIndex]);
    }

    private static LookupMetadataCache LoadLookupMetadataOnce()
    {
        try
        {
            using var booksDocument = ReadJsonAsset(BooksJsonUri);
            using var lastVerseDocument = ReadJsonAsset(LastVerseJsonUri);

            var orderedCodes = new List<string>();
            if (booksDocument.RootElement.TryGetProperty("books_ordered", out var orderedElement))
            {
                foreach (var item in orderedElement.EnumerateArray())
                {
                    var code = item.GetString();
                    if (!string.IsNullOrWhiteSpace(code))
                        orderedCodes.Add(code);
                }
            }

            var nameLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (booksDocument.RootElement.TryGetProperty("book_names_english", out var namesElement))
            {
                foreach (var property in namesElement.EnumerateObject())
                    nameLookup[property.Name] = property.Value.GetString() ?? property.Name;
            }

            var chapterVerseIndex = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in lastVerseDocument.RootElement.EnumerateObject())
            {
                var verses = property.Value.EnumerateArray()
                    .Select(v => v.TryGetInt32(out var n) ? n : 1)
                    .ToArray();
                chapterVerseIndex[property.Name] = verses;
            }

            var books = new List<ScriptureLookupBook>();
            foreach (var code in orderedCodes)
            {
                var name = nameLookup.TryGetValue(code, out var english) ? english : code;
                books.Add(new ScriptureLookupBook(code, name));
            }

            return new LookupMetadataCache { Books = books, ChapterVerseIndex = chapterVerseIndex };
        }
        catch
        {
            return new LookupMetadataCache();
        }
    }

    private static JsonDocument ReadJsonAsset(string assetUri)
    {
        var uri = new Uri(assetUri, UriKind.Absolute);
        using var stream = AssetLoader.Open(uri);
        using var reader = new StreamReader(stream);
        var json = reader.ReadToEnd();
        return JsonDocument.Parse(json);
    }

    private void DebounceReadingProgressSync()
    {
        if (AppVM.SuppressReadingProgressSync)
            return;

        _readingProgressSyncCts?.Cancel();
        _readingProgressSyncCts?.Dispose();

        _readingProgressSyncCts = new CancellationTokenSource();
        var token = _readingProgressSyncCts.Token;

        _ = Task.Delay(500, token).ContinueWith(async _ =>
        {
            if (!token.IsCancellationRequested)
            {
                var bookCode = _selectedLookupBook?.Code ?? _bookCode;
                await AppVM.SyncReadingProgressAsync(bookCode, Math.Max(1, _selectedLookupChapter), Math.Max(1, _selectedLookupVerse)).ConfigureAwait(false);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
