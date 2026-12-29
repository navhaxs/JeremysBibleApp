using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using Xunit;

namespace MyBibleApp.UiTests;

public class ReadingThemeTests
{
    private static Color Resource(string key) => ((ISolidColorBrush)Application.Current!.Resources[key]!).Color;

    [Fact]
    public Task Choosing_Warm_Sets_Its_Colours() => HeadlessSession.RunAsync(async () =>
    {
        var window = UiTestHelpers.OpenMainWindow();
        UiTestHelpers.SetTheme(window, AppTheme.LightWarm);
        Assert.Equal(Color.Parse("#F5F0EF"), Resource("ThemeBackgroundBrush"));
        Assert.Equal(Color.Parse("#46413C"), Resource("ThemeForegroundBrush"));
        Assert.Equal(Color.Parse("#7B746F"), Resource("ReadingMutedBrush"));
        Assert.Equal(Color.Parse("#ACA8A5"), Resource("ReadingLightBrush"));
        Assert.Equal(Color.Parse("#DDD5D2"), Resource("ReadingRuleBrush"));
        await Task.CompletedTask;
    });

    [Fact]
    public Task Every_Theme_Sets_The_Reading_Colours() => HeadlessSession.RunAsync(async () =>
    {
        var window = UiTestHelpers.OpenMainWindow();
        (AppTheme Theme, string Muted, string Light, string Rule)[] expected =
        [
            (AppTheme.LightSepia, "#7D6F5C", "#B3A488", "#DDD0B4"),
            (AppTheme.DarkGrey, "#8F8A86", "#6D6965", "#3D3A38"),
            (AppTheme.DarkBlack, "#8A8A8A", "#666666", "#333333"),
            (AppTheme.LightWhite, "#6F6F6F", "#A9A9A9", "#D8D8D8"),
        ];
        foreach (var (theme, muted, light, rule) in expected)
        {
            UiTestHelpers.SetTheme(window, theme);
            Assert.Equal(Color.Parse(muted), Resource("ReadingMutedBrush"));
            Assert.Equal(Color.Parse(light), Resource("ReadingLightBrush"));
            Assert.Equal(Color.Parse(rule), Resource("ReadingRuleBrush"));
        }
        await Task.CompletedTask;
    });

    [Fact] // the swatches are built before the view has a tab to ask for the saved theme
    public Task The_Menu_Outlines_The_Saved_Theme_After_A_Restart() => HeadlessSession.RunAsync(async () =>
    {
        var window = UiTestHelpers.OpenMainWindow(390, 844);
        UiTestHelpers.SetTheme(window, AppTheme.LightWarm);
        // The save runs in the background: wait until another view model can read it back.
        using (var probe = new AppViewModel())
        {
            Assert.True(UiTestHelpers.WaitUntil(() =>
            {
                _ = probe.LoadThemeFromStorageAsync();
                return probe.SelectedThemeId == AppTheme.LightWarm.Id;
            }, 5000), "the theme was never saved");
        }

        window.Close();
        window = UiTestHelpers.OpenMainWindow(390, 844, resetState: false);
        window.Click(window.FindByName<Button>("AppMenuButton")!);
        Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<StackPanel>("ThemeSwatchPanel") != null, 5000));

        var outlined = window.FindByName<StackPanel>("ThemeSwatchPanel")!.Children.OfType<Button>()
            .Where(b => b.BorderBrush is ISolidColorBrush brush && brush.Color == Color.Parse("#0078D7"))
            .Select(b => (string)b.Tag!);
        Assert.Equal([AppTheme.LightWarm.Id], outlined);

        window.FindByName<Button>("AppMenuButton")!.Flyout!.Hide();
        UiTestHelpers.SetTheme(window, AppTheme.LightWhite); // the theme carries over to later tests
        await Task.CompletedTask;
    });

    [Fact]
    public void White_Stays_The_Default() => Assert.Same(AppTheme.LightWhite, AppTheme.GetById(null));
}
