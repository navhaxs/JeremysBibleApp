using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MyBibleApp.Services.Sync;
using NSubstitute;
using Xunit;

namespace MyBibleApp.Sync.Tests;

/// <summary>MYBIBLEAPP_DISABLE_SYNC must stop silent auth and the auto-sync loop, even with a cached token.</summary>
[Collection("EnvVars")]
public sealed class SyncDisabledTests : IDisposable
{
    private readonly string? _originalDisableSync = Environment.GetEnvironmentVariable(AppEnvironment.DisableSyncVar);
    private readonly IGoogleDriveAuthService _authService = Substitute.For<IGoogleDriveAuthService>();
    private readonly IGoogleDriveSyncService _syncService = Substitute.For<IGoogleDriveSyncService>();
    private readonly SyncCoordinator _coordinator;

    public SyncDisabledTests()
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, null);

        var networkMonitor = Substitute.For<INetworkStatusMonitor>();
        networkMonitor.IsConnected.Returns(true);
        _authService.IsAuthenticated.Returns(true);
        _authService.TrySilentAuthAsync().Returns(AuthenticationResult.Success("token", "user@example.com"));

        _coordinator = new SyncCoordinator(
            _authService,
            _syncService,
            Substitute.For<ISyncQueueManager>(),
            networkMonitor,
            Substitute.For<ILocalStorageProvider>());
    }

    /// <summary>Calls made on the Drive service, ignoring the coordinator's own event subscription in its constructor.</summary>
    private IEnumerable<string> DriveCalls() =>
        _syncService.ReceivedCalls()
            .Select(c => c.GetMethodInfo().Name)
            .Where(n => !n.StartsWith("add_") && !n.StartsWith("remove_"));

    public void Dispose()
    {
        _coordinator.Dispose();
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, _originalDisableSync);
    }

    [Fact]
    public async Task TrySilentAuth_SyncDisabled_ReturnsFalse_AndNeverCallsAuthService()
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, "1");

        var result = await _coordinator.TrySilentAuthAsync();

        Assert.False(result);
        await _authService.DidNotReceive().TrySilentAuthAsync();
    }

    [Fact]
    public async Task StartAutoSync_SyncDisabled_NeverChecksAuthOrSyncs()
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, "1");

        _coordinator.StartAutoSync(TimeSpan.FromMilliseconds(10));
        await Task.Delay(200);

        _ = _authService.DidNotReceive().IsAuthenticated;
    }

    [Fact]
    public async Task Authenticate_SyncDisabled_ReturnsFalse_AndNeverStartsInteractiveSignIn()
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, "1");

        var result = await _coordinator.AuthenticateAsync();

        Assert.False(result);
        await _authService.DidNotReceive().AuthenticateAsync();
    }

    [Fact]
    public async Task ForceSyncAsync_SyncDisabled_Fails_AndNeverTouchesDrive()
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, "1");

        var result = await _coordinator.ForceSyncAsync();

        Assert.False(result.IsSuccess);
        Assert.Empty(DriveCalls());
    }

    [Fact]
    public async Task PullFromDriveAsync_SyncDisabled_Fails_AndNeverTouchesDrive()
    {
        Environment.SetEnvironmentVariable(AppEnvironment.DisableSyncVar, "1");

        var result = await _coordinator.PullFromDriveAsync();

        Assert.False(result.IsSuccess);
        Assert.Empty(DriveCalls());
    }

    [Fact]
    public async Task Authenticate_SyncEnabled_StillDelegates()
    {
        _authService.AuthenticateAsync().Returns(AuthenticationResult.Success("token", "user@example.com"));

        Assert.True(await _coordinator.AuthenticateAsync());
        await _authService.Received(1).AuthenticateAsync();
    }

    [Fact]
    public async Task TrySilentAuth_SyncEnabled_StillDelegates()
    {
        var result = await _coordinator.TrySilentAuthAsync();

        Assert.True(result);
        await _authService.Received(1).TrySilentAuthAsync();
    }

    [Fact]
    public async Task StartAutoSync_SyncEnabled_StillRunsTheLoop()
    {
        _coordinator.StartAutoSync(TimeSpan.FromMilliseconds(10));
        await Task.Delay(200);

        _ = _authService.Received().IsAuthenticated;
    }
}
