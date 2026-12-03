using System.Collections.Concurrent;
using System.Net;
using MyBibleApp.UiTests.Support;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>Plain tests (no UI thread): the seeder must tolerate offline/404/empty/partial downloads.</summary>
public sealed class UsxCacheSeederTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mba-seeder-" + Guid.NewGuid().ToString("N"));
    private string CacheDir => Path.Combine(_root, "cache");

    public UsxCacheSeederTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private sealed class StubHandler(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public ConcurrentBag<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var code = Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath);
            Requests.Add(code);
            return Task.FromResult(respond(code));
        }
    }

    private static HttpResponseMessage Ok(string code) => new(HttpStatusCode.OK) { Content = new StringContent($"<usx>{code}</usx>") };

    private UsxCacheSeeder Seeder(StubHandler handler, params string[] codes) =>
        new(new HttpClient(handler), CacheDir, codes);

    [Fact]
    public async Task EnsureCached_DownloadsMissingBooks_AndWritesUsxFiles()
    {
        var handler = new StubHandler(Ok);

        var result = await Seeder(handler, "gen", "exo", "jhn").EnsureCachedAsync();

        Assert.Equal(3, result.Downloaded);
        Assert.Empty(result.Failed);
        Assert.Equal("<usx>exo</usx>", File.ReadAllText(Path.Combine(CacheDir, "exo.usx")));
        Assert.Equal(3, Directory.GetFiles(CacheDir, "*.usx").Length);
    }

    [Fact]
    public async Task EnsureCached_UsesBsbUrlPattern()
    {
        Uri? seen = null;
        var handler = new StubHandler(_ => Ok("gen"));
        var client = new HttpClient(new CapturingHandler(u => seen = u, handler));

        await new UsxCacheSeeder(client, CacheDir, ["gen"]).EnsureCachedAsync();

        Assert.Equal("https://v1.fetch.bible/bibles/eng_bsb/usx/gen.usx", seen!.ToString());
    }

    private sealed class CapturingHandler(Action<Uri> capture, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            capture(request.RequestUri!);
            return base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task EnsureCached_SkipsBooksAlreadyOnDisk()
    {
        Directory.CreateDirectory(CacheDir);
        File.WriteAllText(Path.Combine(CacheDir, "gen.usx"), "<usx>old</usx>");
        var handler = new StubHandler(Ok);

        var result = await Seeder(handler, "gen", "exo", "jhn").EnsureCachedAsync();

        Assert.Equal(2, handler.Requests.Count);
        Assert.DoesNotContain("gen", handler.Requests);
        Assert.Equal(1, result.AlreadyCached);
        Assert.Equal(2, result.Downloaded);
        Assert.Equal("<usx>old</usx>", File.ReadAllText(Path.Combine(CacheDir, "gen.usx")));
    }

    [Fact]
    public async Task EnsureCached_Http404_RecordsFailure_NoFile_NoThrow()
    {
        var handler = new StubHandler(code => code == "exo" ? new HttpResponseMessage(HttpStatusCode.NotFound) : Ok(code));

        var result = await Seeder(handler, "gen", "exo").EnsureCachedAsync();

        Assert.Equal(["exo"], result.Failed);
        Assert.False(File.Exists(Path.Combine(CacheDir, "exo.usx")));
        Assert.True(File.Exists(Path.Combine(CacheDir, "gen.usx")));
    }

    [Fact]
    public async Task EnsureCached_NetworkException_RecordsFailure_NoThrow()
    {
        var handler = new StubHandler(code => code == "exo" ? throw new HttpRequestException("offline") : Ok(code));

        var result = await Seeder(handler, "gen", "exo").EnsureCachedAsync();

        Assert.Equal(["exo"], result.Failed);
        Assert.Equal(1, result.Downloaded);
    }

    [Fact]
    public async Task EnsureCached_EmptyBody_IsNotSaved()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") });

        var result = await Seeder(handler, "gen").EnsureCachedAsync();

        Assert.Equal(["gen"], result.Failed);
        Assert.False(File.Exists(Path.Combine(CacheDir, "gen.usx")));
    }

    [Fact]
    public async Task EnsureCached_NonUsxBody_IsNotSaved()
    {
        // e.g. a captive-portal HTML page returned with 200: caching it would break that book until the cache is wiped.
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Please log in</html>") });

        var result = await Seeder(handler, "gen").EnsureCachedAsync();

        Assert.Equal(["gen"], result.Failed);
        Assert.False(File.Exists(Path.Combine(CacheDir, "gen.usx")));
    }

    [Fact]
    public async Task EnsureCached_UnexpectedException_RecordsFailure_NoThrow()
    {
        var handler = new StubHandler(code => code == "exo" ? throw new InvalidOperationException("bad charset") : Ok(code));

        var result = await Seeder(handler, "gen", "exo").EnsureCachedAsync();

        Assert.Equal(["exo"], result.Failed);
        Assert.Equal(1, result.Downloaded);
    }

    [Fact]
    public async Task EnsureCached_UnwritableCacheDir_RecordsFailures_NoThrow()
    {
        // A file where the cache directory should be makes every write fail.
        File.WriteAllText(CacheDir, "not a directory");

        var result = await Seeder(new StubHandler(Ok), "gen").EnsureCachedAsync();

        Assert.Equal(["gen"], result.Failed);
    }

    [Fact]
    public async Task EnsureCached_LeavesNoTmpFilesBehind()
    {
        await Seeder(new StubHandler(Ok), "gen", "exo", "jhn").EnsureCachedAsync();

        Assert.Empty(Directory.GetFiles(CacheDir, "*.tmp"));
    }

    [Fact]
    public async Task EnsureCached_StaleTmpFile_DoesNotCountAsCached()
    {
        Directory.CreateDirectory(CacheDir);
        File.WriteAllText(Path.Combine(CacheDir, "gen.usx.abc123.tmp"), "partial");
        var handler = new StubHandler(Ok);

        var result = await Seeder(handler, "gen").EnsureCachedAsync();

        Assert.Equal(0, result.AlreadyCached);
        Assert.Equal(1, result.Downloaded);
    }

    [Fact]
    public void CopyInto_CopiesOnlyUsxFiles_IgnoresTmp()
    {
        Directory.CreateDirectory(CacheDir);
        File.WriteAllText(Path.Combine(CacheDir, "gen.usx"), "<usx/>");
        File.WriteAllText(Path.Combine(CacheDir, "jhn.usx.abc123.tmp"), "partial");
        var dest = Path.Combine(_root, "dest");

        var copied = Seeder(new StubHandler(Ok)).CopyInto(dest);

        Assert.Equal(1, copied);
        Assert.Equal(["gen.usx"], Directory.GetFiles(dest).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void CopyInto_MissingCacheDir_CopiesNothing_NoThrow()
    {
        var copied = Seeder(new StubHandler(Ok)).CopyInto(Path.Combine(_root, "dest"));

        Assert.Equal(0, copied);
    }

    [Fact]
    public void LoadBookCodes_ReadsBooksOrdered_From_Real_BooksJson()
    {
        var codes = UsxCacheSeeder.LoadBookCodes(Path.Combine(RepoPaths.Root, "MyBibleApp", "Assets", "books.json"));

        Assert.Equal(66, codes.Count);
        Assert.Equal("gen", codes[0]);
        Assert.Contains("jhn", codes);
    }
}
