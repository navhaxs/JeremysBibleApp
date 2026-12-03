using System.Text.Json;

namespace MyBibleApp.UiTests.Support;

public sealed record SeedResult(int Downloaded, int AlreadyCached, IReadOnlyList<string> Failed);

/// <summary>
/// Keeps a shared, uncommitted cache of BSB USX files (<c>{code}.usx</c>) so UI tests do not hit fetch.bible:
/// downloads any missing book once, then copies the cache into each run's isolated data dir.
/// Network/HTTP failures never throw: a failed book is reported and the app's own live fetch covers it.
/// </summary>
public sealed class UsxCacheSeeder(HttpClient http, string cacheDir, IReadOnlyList<string> bookCodes)
{
    private const string BaseUrl = "https://v1.fetch.bible/bibles/eng_bsb/usx/";
    private const int MaxParallelDownloads = 4;

    public async Task<SeedResult> EnsureCachedAsync(CancellationToken ct = default)
    {
        try { Directory.CreateDirectory(cacheDir); }
        catch (Exception) { return new SeedResult(0, 0, bookCodes.ToList()); } // unusable cache dir: tests fall back to live fetch

        var missing = bookCodes.Where(code => !File.Exists(PathFor(code))).ToList();
        var alreadyCached = bookCodes.Count - missing.Count;
        var failed = new System.Collections.Concurrent.ConcurrentBag<string>();
        var downloaded = 0;

        await Parallel.ForEachAsync(
            missing,
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelDownloads, CancellationToken = ct },
            async (code, token) =>
            {
                if (await TryDownloadAsync(code, token)) Interlocked.Increment(ref downloaded);
                else failed.Add(code);
            });

        return new SeedResult(downloaded, alreadyCached, failed.OrderBy(c => bookCodes.ToList().IndexOf(c)).ToList());
    }

    /// <summary>Copies the cached <c>*.usx</c> files (never <c>*.tmp</c>) into <paramref name="destDir"/>; returns the count.</summary>
    public int CopyInto(string destDir)
    {
        if (!Directory.Exists(cacheDir)) return 0;

        Directory.CreateDirectory(destDir);
        var count = 0;
        foreach (var file in Directory.GetFiles(cacheDir, "*.usx"))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
            count++;
        }
        return count;
    }

    /// <summary>Reads the <c>books_ordered</c> array from <c>MyBibleApp/Assets/books.json</c>.</summary>
    public static IReadOnlyList<string> LoadBookCodes(string booksJsonPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(booksJsonPath));
        return doc.RootElement.GetProperty("books_ordered").EnumerateArray().Select(e => e.GetString()!).ToList();
    }

    private string PathFor(string code) => Path.Combine(cacheDir, code + ".usx");

    private async Task<bool> TryDownloadAsync(string code, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(new Uri($"{BaseUrl}{code}.usx"), ct);
            if (!response.IsSuccessStatusCode) return false;

            var xml = await response.Content.ReadAsStringAsync(ct);
            // A 200 with a non-USX body (captive portal, error page) must not be cached: it would break the book for good.
            if (!xml.Contains("<usx", StringComparison.Ordinal)) return false;

            // Write to a unique temp file, then move atomically so an interrupted run never leaves a partial .usx.
            var finalPath = PathFor(code);
            var tempPath = finalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(tempPath, xml, ct);
                File.Move(tempPath, finalPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }
}
