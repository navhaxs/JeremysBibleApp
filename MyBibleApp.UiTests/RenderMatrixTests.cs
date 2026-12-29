using System.Security.Cryptography;
using System.Text.Json;
using MyBibleApp.Models;
using MyBibleApp.UiTests.Support;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>
/// Renders every theme x window size x UI state to a PNG plus a manifest.json, for visual review and regression
/// spotting. Select a subset with env vars (comma-separated names; empty = all):
/// MYBIBLEAPP_RENDER_THEMES, MYBIBLEAPP_RENDER_SIZES, MYBIBLEAPP_RENDER_STATES; output dir: MYBIBLEAPP_RENDER_OUT.
/// <c>scripts\render.ps1</c> wraps this. A combination that fails to render fails the test (non-zero exit).
/// </summary>
public class RenderMatrixTests
{
    private static HashSet<string> Selection(string envVar)
    {
        var raw = Environment.GetEnvironmentVariable(envVar);
        return string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string OutputDir() =>
        Environment.GetEnvironmentVariable("MYBIBLEAPP_RENDER_OUT") is { Length: > 0 } dir
            ? Path.GetFullPath(dir)
            : Path.Combine(AppContext.BaseDirectory, "screenshots", "matrix");

    

    [Fact]
    [Trait("Category", "Render")] // about 4 minutes for the full matrix: excluded from scripts\test.ps1 by default, run via scripts\render.ps1
    public async Task RenderMatrix_Renders_All_Selected_Combinations()
    {
        var themes = Selection("MYBIBLEAPP_RENDER_THEMES");
        var sizes = Selection("MYBIBLEAPP_RENDER_SIZES");
        var states = Selection("MYBIBLEAPP_RENDER_STATES");
        var outDir = OutputDir();
        Directory.CreateDirectory(outDir);

        var selectedThemes = AppTheme.All.Where(t => themes.Count == 0 || themes.Contains(t.Id)).ToList();
        var selectedSizes = RenderMatrix.Sizes.Where(s => sizes.Count == 0 || sizes.Contains(s.Name)).ToList();
        var selectedStates = RenderMatrix.States.Where(s => states.Count == 0 || states.Contains(s.Name)).ToList();
        Assert.True(selectedThemes.Count > 0 && selectedSizes.Count > 0 && selectedStates.Count > 0,
            $"selection matched nothing. themes: {string.Join(",", AppTheme.All.Select(t => t.Id))}; " +
            $"sizes: {string.Join(",", RenderMatrix.Sizes.Select(s => s.Name))}; states: {string.Join(",", RenderMatrix.States.Select(s => s.Name))}");

        var entries = new List<RenderEntry>();
        await HeadlessSession.RunAsync(async () =>
        {
            foreach (var theme in selectedThemes)
            foreach (var size in selectedSizes)
            foreach (var state in selectedStates)
                entries.Add(RenderMatrix.RenderOne(theme, size, state, outDir));
            await Task.CompletedTask;
        });

        var manifestPath = Path.Combine(outDir, "manifest.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Render matrix: {entries.Count(e => e.Ok)}/{entries.Count} ok, manifest: {manifestPath}");

        var failures = entries.Where(e => !e.Ok).Select(e => $"{e.Theme}/{e.Size}/{e.State}: {e.Error}").ToList();
        Assert.True(failures.Count == 0, "render failures:\n" + string.Join("\n", failures));
        Assert.Equal(selectedThemes.Count * selectedSizes.Count * selectedStates.Count, entries.Count);
    }

    [Fact]
    public async Task Render_Same_State_Twice_Is_Pixel_Identical()
    {
        var outDir = Path.Combine(OutputDir(), "determinism");
        Directory.CreateDirectory(outDir);
        var theme = AppTheme.LightWhite;
        var size = RenderMatrix.Sizes[0];
        var state = RenderMatrix.States.Single(s => s.Name == "reading");

        string? first = null, second = null;
        await HeadlessSession.RunAsync(async () =>
        {
            first = RenderMatrix.RenderOne(theme, size, state, Path.Combine(outDir, "a")).Path;
            second = RenderMatrix.RenderOne(theme, size, state, Path.Combine(outDir, "b")).Path;
            await Task.CompletedTask;
        });

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(first!))),
                     Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(second!))));
    }

    [Fact]
    public void Matrix_Covers_Five_Themes_Two_Sizes_And_The_Key_States()
    {
        Assert.Equal(["light-white", "light-sepia", "light-warm", "dark-grey", "dark-black"], AppTheme.All.Select(t => t.Id));
        Assert.Equal(["desktop", "phone"], RenderMatrix.Sizes.Select(s => s.Name));
        foreach (var required in new[] { "reading", "picker", "menu", "annotation", "journals", "delete-confirm", "signin-progress", "hover", "pressed" })
            Assert.Contains(required, RenderMatrix.States.Select(s => s.Name));
    }
}
