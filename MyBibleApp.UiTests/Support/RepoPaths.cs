namespace MyBibleApp.UiTests.Support;

public static class RepoPaths
{
    /// <summary>Repo root: the directory containing MyBibleApp.sln, found by walking up from the test binaries.</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>Gitignored, shared BSB USX cache (filled once, copied into each run's data dir).</summary>
    public static string UsxCacheDir => Path.Combine(Root, ".test-cache", "UsxCache");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MyBibleApp.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException($"MyBibleApp.sln not found above {AppContext.BaseDirectory}");
    }
}
