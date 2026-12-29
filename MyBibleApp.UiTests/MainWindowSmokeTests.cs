using Avalonia.Controls;
using Avalonia.Headless;
using MyBibleApp.Services.Sync;
using MyBibleApp.UiTests.Support;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

public class MainWindowSmokeTests
{
    [Fact]
    public async Task MainWindow_Opens_Loads_Default_Chapter_And_Renders()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();

            // Fresh state (OpenMainWindow resets it): the default chapter is Genesis 1:1, and its text must have rendered.
            var loaded = UiTestHelpers.WaitUntil(() =>
                window.FindByName<Button>("HeaderLookupButton")?.Content is TextBlock { Text: "Genesis 1:1" }
                && window.FindByName<MainView>("MainView") is { } main
                && ReaderTestActions.FindParagraph(main, "The Creation") != null);
            Assert.True(loaded, "default chapter never loaded: expected header 'Genesis 1:1' and the 'The Creation' heading");

            Assert.NotNull(window.CaptureRenderedFrame());
            window.Screenshot("mainwindow");
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Run_Uses_Isolated_DataDir()
    {
        await HeadlessSession.RunAsync(async () =>
        {
            var window = UiTestHelpers.OpenMainWindow();

            Assert.Equal(HeadlessSession.DataDir, AppPaths.Root);
            Assert.StartsWith(Path.GetTempPath(), AppPaths.Root);
            window.Close();
            await Task.CompletedTask;
        });
    }

    [Fact]
    public void Run_DataDir_Has_Seeded_Usx_Cache()
    {
        HeadlessSession.EnsureStarted();

        Assert.SkipUnless(File.Exists(Path.Combine(RepoPaths.UsxCacheDir, "gen.usx")),
            "repo USX cache is empty (offline first run): nothing to copy, the app live-fetches instead");

        Assert.True(File.Exists(Path.Combine(AppPaths.UsxCacheDirectory, "gen.usx")),
            "repo-local USX cache was not copied into the run's data dir");
    }

    [Fact]
    public void Run_Has_Sync_Disabled()
    {
        HeadlessSession.EnsureStarted();

        Assert.True(AppEnvironment.IsSyncDisabled);
    }
}
