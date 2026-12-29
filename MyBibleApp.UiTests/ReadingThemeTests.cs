using Avalonia;
using Avalonia.Media;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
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

    [Fact]
    public void White_Stays_The_Default() => Assert.Same(AppTheme.LightWhite, AppTheme.GetById(null));
}
