using System;
using System.IO;

namespace MyBibleApp.Services.Sync;

internal static class SyncStoragePaths
{
    public static string GetLocalStorageDirectory()
    {
        return AppPaths.LocalStorageDirectory;
    }

    public static string GetQueueStorageDirectory()
    {
        return GetLocalStorageDirectory();
    }
}