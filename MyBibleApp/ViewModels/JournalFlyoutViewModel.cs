using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using MyBibleApp.Models;
using MyBibleApp.Services;
using ReactiveUI;

namespace MyBibleApp.ViewModels;

public sealed class JournalFlyoutViewModel : ViewModelBase
{
    private readonly IJournalStore _journalStore;
    private string? _activeJournalId;
    private bool _hasEphemeralStrokes;

    public JournalFlyoutViewModel(IJournalStore journalStore)
    {
        _journalStore = journalStore;
    }

    public ObservableCollection<JournalItem> Journals { get; } = [];

    public string? ActiveJournalId
    {
        get => _activeJournalId;
        private set => this.RaiseAndSetIfChanged(ref _activeJournalId, value);
    }

    public bool HasEphemeralStrokes
    {
        get => _hasEphemeralStrokes;
        set => this.RaiseAndSetIfChanged(ref _hasEphemeralStrokes, value);
    }

    public string CurrentBookCode { get; set; } = string.Empty;
    public int CurrentChapter { get; set; } = 1;

    /// <summary>The font a new journal is drawn in: the reader's choice when the flyout was opened.</summary>
    public string ReadingFontLabel { get; set; } = ReadingFont.Default.Label;
    public double ReadingFontSize { get; set; } = ReadingTextSize.DefaultSize;
    public double ReadingLineHeight { get; set; } = ReadingTextSize.DefaultLineHeight;

    public event EventHandler<string>? JournalActivated;
    public event EventHandler? JournalDeactivated;

    public async Task RefreshAsync()
    {
        var all = await _journalStore.GetAllJournalsAsync();
        Journals.Clear();
        foreach (var j in all)
            Journals.Add(new JournalItem(j) { IsActive = j.Id == _activeJournalId });
    }

    public async Task CreateJournalAsync(string name, string bookCode, int chapter)
    {
        // Stamp the journal with the translation it was written against so reopening it
        // restores that translation (mirrors AppShellView.OnSaveAsJournalRequested).
        var activeTranslationId = await TranslationManager.Instance.GetActiveTranslationIdAsync();
        var request = new JournalCreateRequest
        {
            Name = name,
            TranslationId = activeTranslationId,
            TranslationVersionDate = "",
            ContentHash = "",
            BookCode = bookCode,
            StartChapter = chapter,
            StartVerse = 1,
            EndChapter = chapter,
            EndVerse = 999,
            Layout = JournalLayout.ForNewJournal(ReadingFontLabel, ReadingFontSize, ReadingLineHeight)
        };
        var result = await _journalStore.CreateJournalAsync(request);
        if (!result.IsSuccess) return;

        Journals.Add(new JournalItem(result.Value!));
        ActivateJournal(result.Value!.Id);
    }

    public async Task DeleteJournalAsync(string journalId)
    {
        await _journalStore.DeleteJournalAsync(journalId);
        var toRemove = Journals.FirstOrDefault(j => j.Id == journalId);
        if (toRemove != null) Journals.Remove(toRemove);
        if (ActiveJournalId == journalId)
        {
            ActiveJournalId = null;
            SyncActiveState();
            JournalDeactivated?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task RenameJournalAsync(string journalId, string newName)
    {
        await _journalStore.RenameJournalAsync(journalId, newName);
        await RefreshAsync();
    }

    public void ActivateJournal(string journalId)
    {
        ActiveJournalId = journalId;
        SyncActiveState();
        JournalActivated?.Invoke(this, journalId);
    }

    public void DeactivateJournal()
    {
        ActiveJournalId = null;
        SyncActiveState();
        JournalDeactivated?.Invoke(this, EventArgs.Empty);
    }

    public void SetActiveJournal(string? journalId)
    {
        ActiveJournalId = journalId;
        SyncActiveState();
    }

    private void SyncActiveState()
    {
        foreach (var item in Journals)
            item.IsActive = item.Id == _activeJournalId;
    }
}

public sealed class JournalItem : ReactiveObject
{
    private bool _isActive;

    public JournalItem(Journal journal) => Journal = journal;

    public Journal Journal { get; }
    public string Id => Journal.Id;
    public string Name => Journal.Name;

    public bool IsActive
    {
        get => _isActive;
        set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }
}
