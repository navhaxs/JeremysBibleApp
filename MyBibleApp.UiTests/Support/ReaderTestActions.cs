using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MyBibleApp.Models;
using MyBibleApp.Services;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests.Support;

/// <summary>Reader-level actions and queries shared by the layout tests.</summary>
public static class ReaderTestActions
{
    public static string? HeaderText(Window window) =>
        (window.FindByName<Button>("HeaderLookupButton")?.Content as TextBlock)?.Text;

    public static IEnumerable<(ListBoxItem Item, BibleParagraph Para)> Realized(MainView main) =>
        main.FindByName<ListBox>("ParagraphList")!.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(i => i.DataContext is BibleParagraph)
            .Select(i => (i, (BibleParagraph)i.DataContext!));

    /// <summary>The laid out row of the paragraph with exactly this text, or null. Works for every layout version.</summary>
    public static ListBoxItem? FindParagraph(MainView main, string text) =>
        Realized(main).FirstOrDefault(x => x.Para.Text == text && x.Item.Bounds.Height > 0).Item;

    /// <summary>The journal store the app itself uses (its holder is internal to the app).</summary>
    public static IJournalStore AppJournalStore()
    {
        var holder = typeof(AppShellView).Assembly.GetType("MyBibleApp.Services.SharedSyncRuntime", throwOnError: true)!;
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic;
        var runtime = holder.GetProperty("Instance", any | BindingFlags.Static)!.GetValue(null)!;
        return (IJournalStore)holder.GetProperty("JournalStore", any | BindingFlags.Instance)!.GetValue(runtime)!;
    }

    /// <summary>Navigates like a user: pick book/chapter, open the phone picker, press Go.</summary>
    public static void GoTo(Window window, MainView main, string book, int chapter)
    {
        var vm = (ScriptureViewModel)main.DataContext!;
        vm.SelectedLookupBook = vm.LookupBooks.Single(b => b.Name == book);
        Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupChapters.Count >= chapter), "chapter list never loaded");
        vm.SelectedLookupChapter = chapter;
        Assert.True(UiTestHelpers.WaitUntil(() => vm.LookupVerses.Count > 0 && vm.SelectedLookupVerse == 1), "verse list never loaded");

        // Left part of the header button: at phone width its centre runs under the neighbouring toolbar icons.
        var header = window.FindByName<Button>("HeaderLookupButton")!;
        var c = header.CentreIn(window);
        window.ClickAt(new Point(c.X - header.Bounds.Width / 2 + 40, c.Y));
        // Neighbouring chapters may still be loading after an earlier jump, and that scroll puts the picker back to
        // the chapter on screen. A person is never this quick.
        if (vm.SelectedLookupChapter != chapter)
        {
            vm.SelectedLookupChapter = chapter;
            UiTestHelpers.Settle();
        }

        window.Click(window.FindByName<Button>("CompactLookupGoButton")!);

        Assert.True(UiTestHelpers.WaitUntil(() => HeaderText(window) == $"{book} {chapter}:1"), $"never navigated to {book} {chapter}");
        Assert.True(UiTestHelpers.WaitUntil(() =>
                Realized(main).Count(x => x.Para.StartChapter == chapter && x.Item.Bounds.Height > 0) >= 3),
            $"{book} {chapter} paragraphs never laid out");
        UiTestHelpers.Settle();
    }
}
