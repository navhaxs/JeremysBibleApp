using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia.Android;
using Avalonia.Media;
using MyBibleApp.Services;
using MyBibleApp.Services.Sync;
using AndroidColor = Android.Graphics.Color;

namespace MyBibleApp.Android;

[Activity(
    Label = "MyBibleApp.Android",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
    ResizeableActivity = true,
    // SingleTask ensures OnNewIntent is called (not a second instance) when the
    // browser redirects back via the custom URI scheme.
    LaunchMode = LaunchMode.SingleTask,
    ConfigurationChanges = ConfigChanges.Orientation |
                           ConfigChanges.ScreenSize |
                           ConfigChanges.SmallestScreenSize |
                           ConfigChanges.ScreenLayout |
                           ConfigChanges.Density |
                           ConfigChanges.UiMode)]
// The DataScheme is the reversed client ID of your Android OAuth credential.
// Must match what AndroidGoogleDriveAuthService.GetRedirectUri() produces at runtime.
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "com.googleusercontent.apps.346711458495-tmfikb3tqufvut0ueji94ekhh5rqs3e5",
    DataPath = "/")]
public class MainActivity : AvaloniaMainActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        PlatformHelper.OnNavigationBarColorChanged = ApplyNavigationBarColor;
        PlatformHelper.OnStatusBarColorChanged = ApplyStatusBarColor;

        // Register the URI launcher so AndroidGoogleDriveAuthService can open
        // the Google consent page using an Android ACTION_VIEW Intent.
        AndroidOAuthCallbackBridge.LaunchUri = uri =>
        {
            var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(uri));
            intent.AddFlags(ActivityFlags.NewTask);
            ApplicationContext!.StartActivity(intent);
            return System.Threading.Tasks.Task.CompletedTask;
        };

        // Handle the case where the app was cold-started via the OAuth redirect.
        if (Intent?.Data != null)
            AndroidOAuthCallbackBridge.TryHandleCallback(Intent.Data.ToString()!);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);

        // Called when the browser redirects back to the app via the custom scheme.
        // Example: com.companyname.mybibleapp:/oauth2redirect?code=4/0A...
        if (intent?.Data != null)
            AndroidOAuthCallbackBridge.TryHandleCallback(intent.Data.ToString()!);
    }

    private void ApplyNavigationBarColor(Color color)
    {
        if (Window == null) return;

        Window.SetNavigationBarColor(AndroidColor.Argb(color.A, color.R, color.G, color.B));

        // Adjust nav bar icon color: dark icons on light backgrounds (API 26+).
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            var isLight = color.R * 0.299 + color.G * 0.587 + color.B * 0.114 > 128;
            const SystemUiFlags lightNavBarFlag = SystemUiFlags.LightNavigationBar;
            var current = Window.DecorView.SystemUiFlags;
            Window.DecorView.SystemUiFlags = isLight
                ? current | lightNavBarFlag
                : current & ~lightNavBarFlag;
        }
    }

    // ── Status bar ──────────────────────────────────────────────────────────
    // Up to Android 14 Window.SetStatusBarColor tints the bar. From Android 15 (this app targets 36)
    // edge-to-edge is enforced: the bar is transparent, the setter is ignored, and whatever is behind
    // it shows through (here the window background, i.e. white). So also lay a strip of the header's
    // colour behind the bar, as tall as the status-bar inset. Avalonia's own layout is untouched: it
    // already insets its content below the bar.
    private View? _statusBarScrim;

    private void ApplyStatusBarColor(Color color)
    {
        if (Window == null) return;

        var native = AndroidColor.Argb(color.A, color.R, color.G, color.B);
        Window.SetStatusBarColor(native);
        EnsureStatusBarScrim().SetBackgroundColor(native);

        // Icon colour: dark icons on a light bar, light icons on a dark one.
        var isLight = color.R * 0.299 + color.G * 0.587 + color.B * 0.114 > 128;
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R && Window.InsetsController is { } controller)
        {
            controller.SetSystemBarsAppearance(
                isLight ? (int)WindowInsetsControllerAppearance.LightStatusBars : 0,
                (int)WindowInsetsControllerAppearance.LightStatusBars);
        }
        else if (Build.VERSION.SdkInt >= BuildVersionCodes.M)
        {
            var current = Window.DecorView.SystemUiFlags;
            Window.DecorView.SystemUiFlags = isLight
                ? current | SystemUiFlags.LightStatusBar
                : current & ~SystemUiFlags.LightStatusBar;
        }
    }

    private View EnsureStatusBarScrim()
    {
        if (_statusBarScrim != null) return _statusBarScrim;

        var decor = (ViewGroup)Window!.DecorView;
        var scrim = new View(this);
        decor.AddView(scrim, new global::Android.Widget.FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, GravityFlags.Top));
        decor.SetOnApplyWindowInsetsListener(new StatusBarInsetsListener(scrim));
        decor.RequestApplyInsets();
        _statusBarScrim = scrim;
        return scrim;
    }

    /// <summary>Sizes the scrim to the status-bar inset, then lets the decor view handle insets as usual.</summary>
    private sealed class StatusBarInsetsListener(View scrim) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            var top = Build.VERSION.SdkInt >= BuildVersionCodes.R
                ? insets.GetInsets(WindowInsets.Type.StatusBars()).Top
                : insets.SystemWindowInsetTop;

            if (scrim.LayoutParameters is { } lp && lp.Height != top)
            {
                lp.Height = top;
                scrim.LayoutParameters = lp;
            }

            return v.OnApplyWindowInsets(insets) ?? insets;
        }
    }

    protected override void OnPause()
    {
        base.OnPause();
        AppLifecycleService.Instance.Suspend();
    }

    protected override void OnResume()
    {
        base.OnResume();
        AppLifecycleService.Instance.Resume();
    }
}