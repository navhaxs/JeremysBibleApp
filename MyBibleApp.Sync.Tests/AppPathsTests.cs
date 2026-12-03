using System;
using System.IO;
using MyBibleApp.Services.Sync;
using Xunit;

namespace MyBibleApp.Sync.Tests;

[CollectionDefinition("EnvVars", DisableParallelization = true)]
public sealed class EnvVarsCollection;

[Collection("EnvVars")]
public sealed class AppPathsTests : IDisposable
{
    private readonly string? _originalDataDir = Environment.GetEnvironmentVariable(AppEnvironment.DataDirVar);
    private readonly string? _originalDisableSync = Environment.GetEnvironmentVariable(AppEnvironment.DisableSyncVar);

    public AppPathsTests()
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DataDirVar, null);
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, null);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DataDirVar, _originalDataDir);
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, _originalDisableSync);
    }

    [Fact]
    public void Root_WithoutOverride_IsAppDataMyBibleApp()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyBibleApp");

        Assert.Equal(expected, AppPaths.Root);
    }

    [Fact]
    public void Root_WithOverride_ReturnsOverride_AndDerivedDirectories()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mba-apppaths-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable(AppEnvironment.DataDirVar, dir);

        Assert.Equal(dir, AppPaths.Root);
        Assert.Equal(Path.Combine(dir, "LocalStorage"), AppPaths.LocalStorageDirectory);
        Assert.Equal(Path.Combine(dir, "Translations"), AppPaths.TranslationsDirectory);
        Assert.Equal(Path.Combine(dir, "UsxCache"), AppPaths.UsxCacheDirectory);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Root_BlankOverride_FallsBackToAppData(string value)
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DataDirVar, value);

        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyBibleApp");
        Assert.Equal(expected, AppPaths.Root);
    }

    [Fact]
    public void Root_RelativeOverride_IsMadeAbsolute()
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DataDirVar, "relative-dir");

        Assert.True(Path.IsPathRooted(AppPaths.Root));
        Assert.EndsWith("relative-dir", AppPaths.Root);
    }

    [Fact]
    public void Root_NonExistentOverride_DoesNotCreateOrThrow()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mba-apppaths-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable(AppEnvironment.DataDirVar, dir);

        _ = AppPaths.Root;
        _ = AppPaths.UsxCacheDirectory;

        Assert.False(Directory.Exists(dir));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("no", false)]
    public void IsSyncDisabled_ParsesEnvVar(string? value, bool expected)
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, value);

        Assert.Equal(expected, AppEnvironment.IsSyncDisabled);
    }
}
