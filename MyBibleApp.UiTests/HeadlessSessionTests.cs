using Avalonia.Threading;
using Xunit;

namespace MyBibleApp.UiTests;

/// <summary>
/// The app has work that outlives a test (delayed continuations, thread-pool loads) and posts back to the UI
/// dispatcher when it finishes. The harness has to tolerate that.
/// </summary>
public class HeadlessSessionTests
{
    [Fact]
    public async Task Background_Posts_Between_Tests_Do_Not_Take_Over_The_UI_Thread()
    {
        HeadlessSession.EnsureStarted();
        using var stop = new CancellationTokenSource();
        var poster = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(() => { });
                Thread.Sleep(1);
            }
        }) { IsBackground = true };
        poster.Start();

        try
        {
            for (var i = 0; i < 20; i++)
            {
                await HeadlessSession.RunAsync(() =>
                {
                    Assert.True(Dispatcher.UIThread.CheckAccess(), "a background thread became the UI thread");
                    return Task.CompletedTask;
                });
            }
        }
        finally
        {
            stop.Cancel();
            poster.Join();
        }
    }
}
