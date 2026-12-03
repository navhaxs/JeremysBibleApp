using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MyBibleApp.Views;
using MyBibleApp.UiTests;

namespace MyBibleApp.UiTests.Support;

public static class UiTestHelpers
{
    /// <summary>
    /// Opens a real <see cref="MainWindow"/> (which hosts AppShellView) and waits until startup is finished, i.e. the
    /// full-shell <c>StartupOverlay</c> is gone: before that it swallows pointer input. Call on the UI thread.
    /// </summary>
    public static MainWindow OpenMainWindow(double width = 1280, double height = 800, bool resetState = true)
    {
        // Fresh install by default: earlier tests persisted tabs/preferences that would otherwise leak into this one.
        // Pass resetState: false to test restoring state across a window restart.
        if (resetState) HeadlessSession.ResetAppState();

        var window = new MainWindow { Width = width, Height = height };
        window.Show();
        Settle();

        var ready = WaitUntil(() => window.FindByName<Panel>("StartupOverlay") is { IsVisible: false });
        if (!ready) throw new TimeoutException("StartupOverlay never hid: app startup did not finish within 15s");
        return window;
    }

    /// <summary>Drains pending dispatcher work (layout, bindings, render) so the next assertion sees a stable UI.</summary>
    public static void Settle() => Dispatcher.UIThread.RunJobs();

    /// <summary>
    /// Polls <paramref name="condition"/>, pumping the UI dispatcher between checks, until it is true or the timeout
    /// elapses. Use instead of fixed sleeps for async UI work (chapter loads, debounced updates).
    /// </summary>
    public static bool WaitUntil(Func<bool> condition, int timeoutMs = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            Settle();
            if (condition()) return true;
            if (DateTime.UtcNow >= deadline) return false;
            Thread.Sleep(20);
        }
    }

    /// <summary>First visual descendant of type <typeparamref name="T"/> matching <paramref name="predicate"/>, or null.</summary>
    public static T? Find<T>(this Visual root, Func<T, bool>? predicate = null) where T : Visual =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(v => predicate?.Invoke(v) ?? true);

    /// <summary>First visual descendant of type <typeparamref name="T"/> whose x:Name/Name equals <paramref name="name"/>, or null.</summary>
    public static T? FindByName<T>(this Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    /// <summary>The control whose visible text is exactly <paramref name="text"/> (TextBlock), or its nearest <typeparamref name="T"/> ancestor.</summary>
    public static T? FindByText<T>(this Visual root, string text) where T : Control
    {
        foreach (var tb in root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == text && t.IsEffectivelyVisible))
        {
            if (tb is T direct) return direct;
            var ancestor = tb.FindAncestorOfType<T>();
            if (ancestor != null) return ancestor;
        }
        return null;
    }

    /// <summary>Centre of <paramref name="control"/> in <paramref name="window"/> coordinates.</summary>
    public static Point CentreIn(this Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
        ?? throw new InvalidOperationException($"{control.GetType().Name} is not attached to the window");

    /// <summary>Real pointer click through Avalonia input pipeline (hit-testing included), then lets the UI settle.</summary>
    public static void Click(this Window window, Control target)
    {
        var p = target.CentreIn(window);
        window.MouseMove(p);
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Settle();
    }

    /// <summary>Saves the window rendered frame to <c>screenshots/{name}.png</c> beside the test binaries.</summary>
    public static void Screenshot(this Window window, string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "screenshots", name + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        window.CaptureRenderedFrame()?.Save(path);
        Console.WriteLine($"Screenshot: {path}");
    }
}
