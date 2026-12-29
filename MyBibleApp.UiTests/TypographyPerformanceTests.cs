using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.VisualTree;
using MyBibleApp.Controls;
using MyBibleApp.Models;
using MyBibleApp.Services;
using MyBibleApp.Services.Sync;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>Layout v5 must load and append chapters no slower than the v3 template it replaced.</summary>
public class TypographyPerformanceTests(ITestOutputHelper output)
{
    private const int Runs = 5;

    private sealed record Version(string Template, FontFamily? Font, List<BibleParagraph> Load, List<BibleParagraph> Append)
    {
        public List<double> LoadMs { get; } = [];
        public List<double> AppendMs { get; } = [];
    }

    [Fact]
    [Trait("Category", "Render")] // a timing test: run with scripts\test.ps1 -IncludeRender
    public Task Version_5_is_no_slower_than_version_3() => HeadlessSession.RunAsync(() =>
    {
        HeadlessSession.ResetAppState();
        var book = new UsxBibleParser().Parse(XDocument.Load(
            Path.Combine(AppPaths.UsxCacheDirectory, "psa.usx"), LoadOptions.PreserveWhitespace));

        // The reader's own list, with its styles and margins but no book of its own.
        var main = new MainView();
        var window = new Window { Width = 390, Height = 844, Content = main };
        HeadlessSession.CloseAfterTest(window);
        window.Show();
        UiTestHelpers.Settle();
        var list = main.FindByName<ListBox>("ParagraphList")!;

        static List<BibleParagraph> Chapter(IEnumerable<BibleParagraph> all, int chapter) =>
            all.Where(p => p.StartChapter == chapter).ToList();

        // As the reader prepares them for a version 3 journal.
        var old = book.Paragraphs
            .Select(p => p with { EffectivePoetryLevel = p.IsPoetry ? p.PoetryIndentLevel : 0 })
            .ToList();
        var v3 = new Version("ParagraphTemplateV3", null, Chapter(old, 119), Chapter(old, 118));
        var v5 = new Version("ParagraphTemplateV5", ReadingFont.Default.Family,
            Chapter(book.TypographyParagraphs, 119), Chapter(book.TypographyParagraphs, 118));

        double Timed(IEnumerable<BibleParagraph> add, ObservableCollection<BibleParagraph> items)
        {
            // Else what one step leaves behind is collected during the next, and its pause is timed as that step.
            UiTestHelpers.Settle();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var watch = Stopwatch.StartNew();
            foreach (var paragraph in add) items.Add(paragraph);
            window.UpdateLayout();
            return watch.Elapsed.TotalMilliseconds;
        }

        // The first run of each warms up fonts and compiled code, and is not counted. The two take turns.
        for (var run = 0; run <= Runs; run++)
        {
            foreach (var version in new[] { v3, v5 })
            {
                var items = new ObservableCollection<BibleParagraph>();
                list.ItemsSource = items;
                Assert.True(main.TryFindResource(version.Template, out var template));
                list.ItemTemplate = (IDataTemplate)template!;
                if (version.Font is null) list.ClearValue(Avalonia.Controls.Primitives.TemplatedControl.FontFamilyProperty);
                else list.FontFamily = version.Font;

                var load = Timed(version.Load, items);
                var append = Timed(version.Append, items);
                UiTestHelpers.Settle();

                // Both really were built and laid out, in the same text column.
                var rows = list.GetVisualDescendants().OfType<ListBoxItem>().ToList();
                Assert.Equal(version.Load.Count + version.Append.Count, rows.Count);
                Assert.All(rows, row => Assert.True(row.Bounds.Height > 0));
                Assert.Equal(version == v5, list.GetVisualDescendants().OfType<ScriptureTextBlock>().Any());
                Assert.Equal((24.0, 390.0 - 24), (list.Padding.Left, rows[0].Bounds.Width));

                if (run > 0)
                {
                    version.LoadMs.Add(load);
                    version.AppendMs.Add(append);
                }

                list.ItemsSource = null;
                UiTestHelpers.Settle();
            }
        }

        static double Median(List<double> ms) => ms.Order().ElementAt(ms.Count / 2);
        var (load3, load5) = (Median(v3.LoadMs), Median(v5.LoadMs));
        var (append3, append5) = (Median(v3.AppendMs), Median(v5.AppendMs));
        var report = $"Psalm 119 load ({v5.Load.Count} paragraphs): v3 {load3:F1} ms, v5 {load5:F1} ms. " +
                     $"Append Psalm 118 ({v5.Append.Count}): v3 {append3:F1} ms, v5 {append5:F1} ms.";
        output.WriteLine(report);

        Assert.True(load5 <= load3, report);
        Assert.True(append5 <= append3, report);
        return Task.CompletedTask;
    });
}
