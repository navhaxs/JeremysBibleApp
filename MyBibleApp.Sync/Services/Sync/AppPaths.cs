using System;
using System.IO;

namespace MyBibleApp.Services.Sync;

/// <summary>
/// Single source for the app's on-disk data locations. Defaults to <c>%APPDATA%\MyBibleApp</c>;
/// <see cref="AppEnvironment.DataDirVar"/> redirects it (used by UI tests so they never touch real user data).
/// Never creates directories: callers do that when they write.
/// </summary>
public static class AppPaths
{
    public static string Root
    {
        get
        {
            var overrideDir = Environment.GetEnvironmentVariable(AppEnvironment.DataDirVar);
            if (!string.IsNullOrWhiteSpace(overrideDir))
                return Path.GetFullPath(overrideDir);

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyBibleApp");
        }
    }

    public static string LocalStorageDirectory => Path.Combine(Root, "LocalStorage");

    public static string TranslationsDirectory => Path.Combine(Root, "Translations");

    public static string UsxCacheDirectory => Path.Combine(Root, "UsxCache");
}
