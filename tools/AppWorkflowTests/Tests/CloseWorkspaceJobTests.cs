using System.Collections.Concurrent;
using AppWorkflowTests.Fakes;
using TextureStudio.App.Services;
using Xunit;

namespace AppWorkflowTests;

/// <summary>Defect 1. <c>StudioState.CloseWorkspaceAsync</c> (StudioState.cs:5122-5129) calls
/// <c>ResetSessionState</c> (5131-5147), which does <c>Jobs.Clear()</c> (5144) without cancelling
/// any job's <c>Cts</c>. A queued countdown or in-flight request keeps running against a session
/// that no longer lists it. These tests prove the reset behaviour on the real method only; they
/// do not run a real batch loop or browser persistence (see README).</summary>
public sealed class CloseWorkspaceJobTests : IAsyncLifetime
{
    private readonly StudioHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    /// <summary>GREEN control (source-confirmed): closing forgets every job, tab and the active
    /// job, and — with the workspace closed — makes no interop call and no HTTP send.</summary>
    [Fact]
    public async Task Control_CloseWorkspaceAsync_ForgetsEveryJob_WithoutJsOrHttp()
    {
        var group = TinyFixtures.Group();
        var batch = new CancellationTokenSource();
        var queued = _h.Track(TinyFixtures.Job(group, JobState.Queued, batch, "queued (batch)"));
        var running = _h.Track(TinyFixtures.Job(group, JobState.Running, batch, "running (batch)"));
        var ready = _h.Track(TinyFixtures.Job(group, JobState.Ready, new CancellationTokenSource(), "ready"));
        _h.State.Jobs.AddRange([queued, running, ready]);
        _h.State.OpenTabs.Add(ready);
        _h.State.ActiveJob = ready;
        Assert.False(_h.Workspace.IsOpen);

        await _h.State.CloseWorkspaceAsync().WaitAsync(HarnessBounds.Settle);

        Assert.Empty(_h.State.Jobs);
        Assert.Empty(_h.State.OpenTabs);
        Assert.Null(_h.State.ActiveJob);
        Assert.False(_h.Workspace.IsOpen);
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);
    }

    /// <summary>RED on current source. Queued and Running jobs — two sharing one batch token
    /// source, one with its own — must have their tokens cancelled by the close, and cancelled
    /// while they are still listed in <c>Jobs</c> (observed by a token callback, so the order is
    /// seen at the instant of cancellation, not inferred afterwards).
    ///
    /// The Ready job is present only so the list is mixed; its token is deliberately NOT asserted
    /// either way (see README: whether a finished job's, or a finished sibling's shared, token
    /// should survive a close is not established by the source).</summary>
    [Fact]
    public async Task CloseWorkspaceAsync_CancelsQueuedAndRunningJobTokens_BeforeForgettingThem()
    {
        var group = TinyFixtures.Group();
        var batch = new CancellationTokenSource();
        var queued = _h.Track(TinyFixtures.Job(group, JobState.Queued, batch, "queued (batch)"));
        var runningSibling = _h.Track(TinyFixtures.Job(group, JobState.Running, batch, "running (batch)"));
        var runningSolo = _h.Track(TinyFixtures.Job(group, JobState.Running, new CancellationTokenSource(), "running (own source)"));
        var ready = _h.Track(TinyFixtures.Job(group, JobState.Ready, new CancellationTokenSource(), "ready (own source)"));
        _h.State.Jobs.AddRange([queued, runningSibling, runningSolo, ready]);

        GenerationJob[] inFlight = [queued, runningSibling, runningSolo];
        var cancelledAfterForgotten = new ConcurrentQueue<string>();
        var registrations = inFlight
            .Select(job => job.Cts.Token.Register(() =>
            {
                if (!_h.State.Jobs.Contains(job))
                {
                    cancelledAfterForgotten.Enqueue(job.VariantLabel!);
                }
            }))
            .ToList();
        try
        {
            Assert.All(inFlight, job => Assert.False(job.Cts.IsCancellationRequested)); // precondition

            await _h.State.CloseWorkspaceAsync().WaitAsync(HarnessBounds.Settle);

            Assert.Empty(_h.State.Jobs);
            Assert.Equal(0, _h.Http.Sends);
            Assert.Empty(_h.Js.UnexpectedCalls);

            var stillLive = inFlight
                .Where(job => !job.Cts.IsCancellationRequested)
                .Select(job => job.VariantLabel!)
                .ToList();
            // PREDICTED RED: Assert.Empty() Failure: Collection was not empty
            //   Collection: ["queued (batch)", "running (batch)", "running (own source)"]
            Assert.Empty(stillLive);
            Assert.Empty(cancelledAfterForgotten);
        }
        finally
        {
            // Before harness cleanup cancels these sources, so the probe cannot fire late.
            foreach (var registration in registrations)
            {
                registration.Dispose();
            }
            await _h.ReleaseAndDrainAsync();
        }
    }
}
