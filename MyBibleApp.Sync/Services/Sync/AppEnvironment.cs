using System;

namespace MyBibleApp.Services.Sync;

/// <summary>
/// Environment-variable switches used by the automated UI test harness. Unset = normal app behaviour.
/// Values are read on every call (not cached) so tests can toggle them.
/// </summary>
public static class AppEnvironment
{
    /// <summary>Overrides the <c>%APPDATA%\MyBibleApp</c> data root.</summary>
    public const string DataDirVar = "MYBIBLEAPP_DATA_DIR";

    /// <summary>"1"/"true" disables Google Drive auto-sync and silent sign-in.</summary>
    public const string DisableSyncVar = "MYBIBLEAPP_DISABLE_SYNC";

    public static bool IsSyncDisabled
    {
        get
        {
            var value = Environment.GetEnvironmentVariable(DisableSyncVar);
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
