using AppWorkflowTests.Fakes;
using TextureStudio.App.Services;
using Xunit;

namespace AppWorkflowTests;

/// <summary>Defect 3. <c>ReviseJobAsync</c> (StudioState.cs:4984-5091) checks only marks and
/// credential (4986-4998), then awaits <c>codec.AnnotatePngAsync</c> (5004-5005) BEFORE it
/// touches the job's state (Queued at 5013). Nothing claims the job across that await, so a
/// second call on the same Ready job is accepted and requests a second annotation. The
/// annotation is held by a test-controlled TaskCompletionSource; every one is cancelled in
/// finally (and again on dispose) so a red test cannot leak a parked workflow.</summary>
public sealed class ReviseClaimTests : IAsyncLifetime
{
    private readonly StudioHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    /// <summary>RED on current source.</summary>
    [Fact]
    public async Task ReviseJobAsync_CalledTwiceBeforeAnnotationReturns_IsAcceptedOnce()
    {
        _h.UseDummyGeminiKey();
        var job = _h.Track(TinyFixtures.ReadyWithMarkedRegion(
            TinyFixtures.Group(), new CancellationTokenSource(), "double"));
        _h.State.Jobs.Add(job);
        try
        {
            var first = _h.Track(_h.State.ReviseJobAsync(job));
            // Observed synchronously: ReviseJobAsync has returned to us at its first incomplete
            // await, which is the held annotation.
            var stateWhileFirstAwaitsAnnotation = job.State;
            Assert.False(first.IsCompleted);          // precondition: parked on the held annotation
            Assert.Equal(1, _h.Js.AnnotationCount);   // precondition

            _h.Track(_h.State.ReviseJobAsync(job));

            Assert.Empty(_h.Js.UnexpectedCalls);
            Assert.Equal(0, _h.Http.Sends);
            // PREDICTED RED: Assert.Equal() Failure: Values differ — Expected: 1, Actual: 2
            Assert.Equal(1, _h.Js.AnnotationCount);
            // Also red today (Ready), but not reached while the line above fails.
            Assert.NotEqual(JobState.Ready, stateWhileFirstAwaitsAnnotation);
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }

    /// <summary>GREEN control (source-confirmed: 4989-4993). A job with sheet bytes but no
    /// marked block is refused before any interop call and stays Ready.</summary>
    [Fact]
    public async Task Control_ReviseJobAsync_WithoutMarkedRegions_IsRejectedBeforeAnyJsCall()
    {
        _h.UseDummyGeminiKey();
        var job = _h.Track(TinyFixtures.Job(
            TinyFixtures.Group(), JobState.Ready, new CancellationTokenSource(), "unmarked"));
        job.RawPng = TinyFixtures.Png();

        await _h.State.ReviseJobAsync(job).WaitAsync(HarnessBounds.Settle);

        Assert.Equal(JobState.Ready, job.State);
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);
        Assert.StartsWith("⚠", _h.State.Banner);
    }

    /// <summary>GREEN control (source-confirmed: 4994-4998, 585-588). Without any key the
    /// revision is refused before any interop call. Proves the dummy key — not anything read
    /// from disk or environment — is what lets the other tests reach the annotation.</summary>
    [Fact]
    public async Task Control_ReviseJobAsync_WithoutCredential_IsRejectedBeforeAnyJsCall()
    {
        var job = _h.Track(TinyFixtures.ReadyWithMarkedRegion(
            TinyFixtures.Group(), new CancellationTokenSource(), "no key"));
        Assert.Equal("", _h.State.ApiKey);
        Assert.False(_h.State.HasProviderCredential);

        await _h.State.ReviseJobAsync(job).WaitAsync(HarnessBounds.Settle);

        Assert.Equal(JobState.Ready, job.State);
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);
        Assert.StartsWith("⚠", _h.State.Banner);
    }

    /// <summary>GREEN control on current source; a guard for a future claim-before-await fix.
    /// When the annotation faults, the job must end Ready, keep its marks, and accept a fresh
    /// revision (a second annotation is requested). Its token is not asserted: a fix may use a
    /// per-revision source, and ReviseJobAsync re-arms a cancelled one anyway (5007-5010).
    ///
    /// Today the fault escapes ReviseJobAsync (the annotation await at 5004 is outside the try
    /// at 5017) and the job was never moved off Ready. Whether the fault should escape or become
    /// a status message is NOT established, so either outcome is tolerated; only a timeout fails.</summary>
    [Fact]
    public async Task Control_ReviseJobAsync_AnnotationFailure_LeavesJobReadyAndRevisable()
    {
        _h.UseDummyGeminiKey();
        var job = _h.Track(TinyFixtures.ReadyWithMarkedRegion(
            TinyFixtures.Group(), new CancellationTokenSource(), "annotation fails"));
        _h.State.Jobs.Add(job);
        try
        {
            var first = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.Equal(1, _h.Js.AnnotationCount);

            _h.Js.Annotation(0).Completion.SetException(new ScriptedAnnotationFailure());
            try
            {
                await first.WaitAsync(HarnessBounds.Settle);
            }
            catch (ScriptedAnnotationFailure)
            {
                // Current behaviour; not asserted either way.
            }

            Assert.Equal(JobState.Ready, job.State);
            Assert.Single(job.Blocks);
            Assert.Equal(0, _h.Http.Sends);

            var second = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.Equal(2, _h.Js.AnnotationCount);
            Assert.False(second.IsCompleted);
            Assert.Empty(_h.Js.UnexpectedCalls);
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }

    private sealed class ScriptedAnnotationFailure()
        : Exception("AppWorkflowTests: scripted annotatePng failure.");
}
