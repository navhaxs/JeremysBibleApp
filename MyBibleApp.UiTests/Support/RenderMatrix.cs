using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using MyBibleApp.Models;
using MyBibleApp.Views;

namespace MyBibleApp.UiTests.Support;

public sealed record RenderSize(string Name, double Width, double Height);

/// <summary>A named UI state: <see cref="Apply"/> drives an already-open, themed window into it. UI thread only.</summary>
public sealed record RenderState(string Name, Action<MainWindow> Apply);

public sealed record RenderEntry(string Theme, string Size, string State, string? Path, long Bytes, bool Ok, string? Error);

/// <summary>Theme x size x state registry plus the single-render routine used by the render matrix and CLI.</summary>
public static class RenderMatrix
{
    /// <summary>A PNG smaller than this is a blank/failed frame (real renders are tens of KB).</summary>
    private const long MinPngBytes = 3000;

    public static IReadOnlyList<RenderSize> Sizes { get; } =
    [
        new("desktop", 1280, 800),
        new("phone", 390, 844),
    ];

    public static IReadOnlyList<RenderState> States { get; } =
    [
        new("reading", _ => { }),
        new("psalm", w => ShowPassage(w, "Psalms", 25)),
        new("book-start", w => ShowPassage(w, "Psalms", 1)),
        new("drop-cap", w => ShowPassage(w, "John", 3)),
        new("picker", w =>
        {
            w.ClickAt(HeaderPoint(w));
            // Wide windows open the flyout; phone-width ones open the full-screen overlay instead.
            WaitFor(w, "LookupBooksList or CompactLookupOverlay", () =>
                w.FindByName<ListBox>("LookupBooksList") != null
                || w.FindByName<Grid>("CompactLookupOverlay") is { IsVisible: true });
        }),
        new("menu", w =>
        {
            w.Click(Need<Button>(w, "AppMenuButton"));
            WaitFor(w, "ThemeSwatchPanel", () => w.FindByName<StackPanel>("ThemeSwatchPanel") != null);
        }),
        new("annotation", w =>
        {
            Need<ToggleButton>(w, "AnnotationToggle").IsChecked = true;
            WaitFor(w, "AnnotationSection", () => w.FindByName<Border>("AnnotationSection") is { IsVisible: true });
        }),
        new("journals", w =>
        {
            w.Click(Need<Button>(w, "JournalsButton"));
            WaitFor(w, "JournalFlyoutView", () => w.FindByName<JournalFlyoutView>("JournalFlyoutView") is { IsVisible: true });
        }),
        // Overlays that are normally raised by private code paths: shown directly so their styling can be reviewed.
        new("delete-confirm", w =>
        {
            Need<TextBlock>(w, "DeleteConfirmMessage").Text = "Delete this journal? This cannot be undone.";
            Need<Panel>(w, "DeleteConfirmOverlay").IsVisible = true;
        }),
        new("signin-progress", w =>
        {
            Need<TextBlock>(w, "SignInStatusText").Text = "Signing in with Google...";
            Need<Panel>(w, "SignInProgressOverlay").IsVisible = true;
        }),
        new("hover", w =>
        {
            w.MouseMove(HeaderPoint(w));
        }),
        new("pressed", w =>
        {
            var p = HeaderPoint(w);
            w.MouseMove(p);
            w.MouseDown(p, MouseButton.Left); // no MouseUp: capture the pressed visual
        }),
    ];

    /// <summary>Opens a fresh window at <paramref name="size"/>, applies the theme and state, saves a PNG, closes. Never throws.</summary>
    public static RenderEntry RenderOne(AppTheme theme, RenderSize size, RenderState state, string outDir)
    {
        MainWindow? window = null;
        try
        {
            Directory.CreateDirectory(outDir);
            window = UiTestHelpers.OpenMainWindow(size.Width, size.Height);
            UiTestHelpers.SetTheme(window, theme);
            state.Apply(window);
            UiTestHelpers.Settle();

            var path = Path.Combine(outDir, $"{theme.Id}-{size.Name}-{state.Name}.png");
            var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("renderer produced no frame");
            frame.Save(path);
            var bytes = new FileInfo(path).Length;
            return bytes < MinPngBytes
                ? new RenderEntry(theme.Id, size.Name, state.Name, path, bytes, false, $"frame looks blank ({bytes} bytes)")
                : new RenderEntry(theme.Id, size.Name, state.Name, path, bytes, true, null);
        }
        catch (Exception ex)
        {
            return new RenderEntry(theme.Id, size.Name, state.Name, null, 0, false, $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try { window?.Close(); } catch { /* best effort */ }
        }
    }

    private static void ShowPassage(MainWindow w, string book, int chapter)
    {
        var main = Need<MainView>(w, "MainView");
        WaitFor(w, "the first chapter", () => ReaderTestActions.HeaderText(w) == "Genesis 1:1"
            && ReaderTestActions.Realized(main).Any(x => x.Item.Bounds.Height > 0));

        // The picker helper only works at phone width: navigate there, then give the window its size back.
        var (width, height) = (w.Width, w.Height);
        (w.Width, w.Height) = (390, 844);
        UiTestHelpers.Settle();
        ReaderTestActions.GoTo(w, main, book, chapter);
        (w.Width, w.Height) = (width, height);
        UiTestHelpers.Settle();

        // The new width rewraps the text, so go to the top of the chapter again.
        var jump = main.NavigateToVerseAsync(chapter, 1);
        WaitFor(w, $"{book} {chapter}", () => jump.IsCompletedSuccessfully);
    }

    /// <summary>
    /// A point on the header lookup button that is reliably its own: 40px in from its left edge. At phone width the
    /// button (MinWidth 230) runs under the neighbouring toolbar icons, so its centre would hit the wrong control.
    /// </summary>
    private static Avalonia.Point HeaderPoint(Window w)
    {
        var button = Need<Button>(w, "HeaderLookupButton");
        var centre = button.CentreIn(w);
        return new Avalonia.Point(centre.X - button.Bounds.Width / 2 + 40, centre.Y);
    }

    private static T Need<T>(Avalonia.Visual root, string name) where T : Control =>
        root.FindByName<T>(name) ?? throw new InvalidOperationException($"control '{name}' not found in the visual tree");

    private static void WaitFor(Avalonia.Visual _, string what, Func<bool> condition)
    {
        if (!UiTestHelpers.WaitUntil(condition, 5000))
            throw new TimeoutException($"'{what}' never appeared");
    }
}
