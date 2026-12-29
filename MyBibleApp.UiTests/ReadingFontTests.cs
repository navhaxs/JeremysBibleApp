using Avalonia.Media;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using MyBibleApp.ViewModels;
using MyBibleApp.Views;
using Xunit;

namespace MyBibleApp.UiTests;

public class ReadingFontTests
{
    private static GlyphTypeface Face(ReadingFont font, FontStyle style, FontWeight weight)
    {
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(font.Family, style, weight), out var face));
        return face!;
    }

    [Fact]
    public Task Every_Font_Loads_Its_Own_Family_With_Verse_Digits() => HeadlessSession.RunAsync(async () =>
    {
        foreach (var font in ReadingFont.All)
        foreach (var (style, weight) in new[] { (FontStyle.Normal, FontWeight.Normal), (FontStyle.Normal, FontWeight.Bold), (FontStyle.Italic, FontWeight.Bold) })
        {
            var face = Face(font, style, weight);
            Assert.Contains(font.Label.Split(' ')[0], face.FamilyName);

            // Verse numbers are always drawn upright, so only those faces need the digits (EB Garamond's italics have none).
            if (style != FontStyle.Normal) continue;
            foreach (var c in "⁰¹²³⁴⁵⁶⁷⁸⁹") Assert.True(face.CharacterToGlyphMap.ContainsGlyph(c), $"{font.Label} {weight} lacks U+{(int)c:X4}");
        }
        await Task.CompletedTask;
    });

    [Fact]
    public Task Italic_And_Bold_Use_Real_Faces_Not_Synthesised_Ones() => HeadlessSession.RunAsync(async () =>
    {
        foreach (var font in ReadingFont.All)
        foreach (var style in new[] { FontStyle.Normal, FontStyle.Italic })
        foreach (var weight in new[] { FontWeight.Normal, FontWeight.Bold })
        {
            // The Inter package ships upright faces only, so its italic is slanted by the renderer.
            if (font.Id == "inter" && style == FontStyle.Italic) continue;

            var face = Face(font, style, weight);
            var wanted = $"{font.Label} {style} {weight}";
            Assert.True(face.FontSimulations == FontSimulations.None, $"{wanted} is synthesised ({face.FontSimulations})");
            Assert.True(face.Style == style && face.Weight == weight, $"{wanted} resolved to {face.Style} {face.Weight}");
        }
        await Task.CompletedTask;
    });

    [Fact]
    public void Fonts_Are_Listed_In_Picker_Order_With_Source_Serif_The_Default()
    {
        Assert.Equal(["source-serif-4", "literata", "eb-garamond", "inter"], ReadingFont.All.Select(f => f.Id));
        Assert.Equal("Source Serif 4", ReadingFont.Default.Label);
        foreach (var font in ReadingFont.All) Assert.Same(font, ReadingFont.GetById(font.Id));
    }

    [Fact]
    public void Unknown_Ids_Fall_Back()
    {
        Assert.Same(ReadingFont.Default, ReadingFont.GetById("comic-sans"));
        Assert.Same(ReadingFont.Default, ReadingFont.GetById(null));
        Assert.Equal("Inter", ReadingFont.FromJournal("").Name);
    }

    [Fact]
    public void A_Journal_Font_Is_A_Label_Or_A_Family_Name()
    {
        foreach (var font in ReadingFont.All) Assert.Equal(font.Family, ReadingFont.FromJournal(font.Label));
        Assert.Equal(new FontFamily("Georgia"), ReadingFont.FromJournal("Georgia"));
        Assert.Equal(ReadingFont.GetById("inter").Family, ReadingFont.FromJournal(null));
    }

    [Fact]
    public Task The_Chosen_Font_Is_Restored_After_A_Restart() => HeadlessSession.RunAsync(async () =>
    {
        var window = UiTestHelpers.OpenMainWindow();
        var chosen = (AppViewModel)window.Find<AppShellView>()!.DataContext!;
        Assert.Same(ReadingFont.Default, chosen.SelectedReadingFont);

        var changed = new List<string?>();
        chosen.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        chosen.SelectedReadingFontId = "literata";
        Assert.Equal("Literata", chosen.SelectedReadingFont.Label);
        Assert.Contains(nameof(AppViewModel.SelectedReadingFontId), changed);
        Assert.Contains(nameof(AppViewModel.SelectedReadingFont), changed);

        // The save runs in the background: wait until another view model can read it back.
        using (var probe = new AppViewModel())
        {
            Assert.True(UiTestHelpers.WaitUntil(() =>
            {
                _ = probe.LoadReadingFontFromStorageAsync();
                return probe.SelectedReadingFontId == "literata";
            }, 5000), "the font choice was never saved");
        }

        window.Close();
        var reopened = UiTestHelpers.OpenMainWindow(resetState: false);
        var restored = (AppViewModel)reopened.Find<AppShellView>()!.DataContext!;
        Assert.Equal("literata", restored.SelectedReadingFontId);
        await Task.CompletedTask;
    });
}
