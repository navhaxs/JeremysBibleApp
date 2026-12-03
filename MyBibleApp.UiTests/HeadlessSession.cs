using Avalonia;
using Avalonia.Headless;
using MyBibleApp.Services.Sync;
using MyBibleApp.UiTests.Support;

namespace MyBibleApp.UiTests;

/// <summary>Avalonia app configuration for headless runs: the real <see cref="App"/> (so styles/themes match), real Skia rendering, no display.</summary>
public static class HeadlessEntry
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<MyBibleApp.App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Process-wide headless UI session. Started lazily on first use: points all app state at a throw-away temp dir,
/// turns Google sync off, then boots <see cref="HeadlessUnitTestSession"/>. Env vars must be set before any app
/// type is touched (static initialisers read them once).
/// </summary>
public static class HeadlessSession
{
    private static readonly object Gate = new();
    private static HeadlessUnitTestSession? _session;

    /// <summary>Temp data dir for this test run (what <see cref="AppPaths.Root"/> resolves to).</summary>
    public static string DataDir { get; private set; } = "";

    public static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_session != null) return;

            DataDir = Path.Combine(Path.GetTempPath(), "MyBibleUiTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataDir);
            Environment.SetEnvironmentVariable(AppEnvironment.DataDirVar, DataDir);
            Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, "1");

            // Registered first so a failed start never leaks the temp dir.
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try { _session?.Dispose(); } catch { /* best effort */ }
                try { Directory.Delete(DataDir, recursive: true); } catch { /* best effort */ }
            };

            try { SeedUsxCache(); }
            catch (Exception ex) { Console.WriteLine($"USX cache seeding skipped ({ex.GetType().Name}: {ex.Message}); the app will live-fetch."); }

            _session = HeadlessUnitTestSession.StartNew(typeof(HeadlessEntry));
        }
    }

    /// <summary>
    /// Fills the shared repo-local USX cache once (all 66 BSB books), then copies it into this run's data dir so the
    /// app finds every book on disk. If offline, logs and carries on: the app live-fetches what is missing.
    /// </summary>
    private static void SeedUsxCache()
    {
        var codes = UsxCacheSeeder.LoadBookCodes(Path.Combine(RepoPaths.Root, "MyBibleApp", "Assets", "books.json"));
        var seeder = new UsxCacheSeeder(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, RepoPaths.UsxCacheDir, codes);

        var result = seeder.EnsureCachedAsync().GetAwaiter().GetResult();
        var copied = seeder.CopyInto(AppPaths.UsxCacheDirectory);

        Console.WriteLine($"Seeded USX cache: {result.Downloaded} downloaded, {result.AlreadyCached} cached, " +
                          $"{result.Failed.Count} failed ({string.Join(",", result.Failed)}); {copied} files copied to {AppPaths.UsxCacheDirectory}");
    }

    /// <summary>
    /// Deletes everything the app persisted under <see cref="DataDir"/> (tabs, preferences, journals, local storage)
    /// except the seeded <c>UsxCache</c>, so the next window starts from a fresh install. Close the previous window
    /// first: detaching it cancels its pending debounced writes.
    /// </summary>
    public static void ResetAppState()
    {
        EnsureStarted();
        foreach (var entry in Directory.GetFileSystemEntries(DataDir))
        {
            if (string.Equals(Path.GetFileName(entry), "UsxCache", StringComparison.OrdinalIgnoreCase)) continue;
            if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
            else File.Delete(entry);
        }
    }

    /// <summary>Runs <paramref name="body"/> on the headless UI thread and returns when it completes.</summary>
    public static Task Run(Action body)
    {
        EnsureStarted();
        return _session!.Dispatch(body, CancellationToken.None);
    }

    /// <summary>
    /// Runs an async <paramref name="body"/> on the headless UI thread, pumping its dispatcher until it finishes, and
    /// surfaces its exceptions. A plain <c>Dispatch(Func&lt;Task&gt;)</c> would bind to <c>Dispatch&lt;Task&gt;(Func&lt;T&gt;)</c>
    /// and return after the first await without observing the body (assertions could never fail), hence the wrapper.
    /// </summary>
    public static Task RunAsync(Func<Task> body)
    {
        EnsureStarted();
        return _session!.Dispatch<object?>(async () => { await body(); return null; }, CancellationToken.None);
    }
}
