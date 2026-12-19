using System;
using System.Runtime.InteropServices;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;

namespace MyBibleApp.Services;

/// <summary>
/// Helper class to determine the current platform
/// </summary>
public static class PlatformHelper
{
    private static readonly OSPlatform AndroidPlatform = OSPlatform.Create("ANDROID");
    private static readonly OSPlatform IosPlatform = OSPlatform.Create("IOS");

    /// <summary>
    /// Gets whether the app is running on Android
    /// </summary>
    public static bool IsAndroid
    {
        get
        {
            try
            {
                return RuntimeInformation.IsOSPlatform(AndroidPlatform)
                       || string.Equals(Environment.GetEnvironmentVariable("ANDROID_RUNTIME"), "1", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Gets whether the app is running on iOS
    /// </summary>
    public static bool IsIOS
    {
        get
        {
            try
            {
                return RuntimeInformation.IsOSPlatform(IosPlatform);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Gets whether the app is running on a desktop platform
    /// </summary>
    public static bool IsDesktop => !IsAndroid && !IsIOS &&
                                    (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ||
                                     RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
                                     RuntimeInformation.IsOSPlatform(OSPlatform.OSX));

    /// <summary>
    /// Gets the current platform name
    /// </summary>
    public static string GetPlatformName()
    {
        if (IsAndroid) return "Android";
        if (IsIOS) return "iOS";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return "Windows";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return "Linux";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return "macOS";
        return "Unknown";
    }

    /// <summary>
    /// Set by Android MainActivity to update the system navigation bar color when the app theme changes.
    /// </summary>
    public static Action<Color>? OnNavigationBarColorChanged { get; set; }

    /// <summary>
    /// The colour the Android status bar should take (the header bar's colour), most recent first.
    /// The theme can be applied before MainActivity has registered its handler, so the colour is
    /// remembered and replayed when the handler is set.
    /// </summary>
    public static Color? StatusBarColor { get; private set; }

    private static Action<Color>? _onStatusBarColorChanged;

    /// <summary>
    /// Set by Android MainActivity to tint the system status bar to match the app's header bar.
    /// Assigning replays the latest colour, if any.
    /// </summary>
    public static Action<Color>? OnStatusBarColorChanged
    {
        get => _onStatusBarColorChanged;
        set
        {
            _onStatusBarColorChanged = value;
            if (value != null && StatusBarColor is { } c) value(c);
        }
    }

    /// <summary>Records and applies the status bar colour (no-op on platforms without a handler).</summary>
    public static void SetStatusBarColor(Color color)
    {
        StatusBarColor = color;
        _onStatusBarColorChanged?.Invoke(color);
    }
}


