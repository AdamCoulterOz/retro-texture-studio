using AppWorkflowTests.Fakes;
using TextureStudio.App.Services;
using Xunit;

namespace AppWorkflowTests;

/// <summary>Defect 2. <c>StartGenerationJobAsync</c> gives every version of a batch the SAME
/// token source (StudioState.cs:4758, 4775). <c>ReviseJobAsync</c> only replaces a job's
/// <c>Cts</c> when it is already cancelled (5007-5010), so revising a sibling whose batch source
/// is still live arms the revision on the shared source, and <c>CancelJob</c> (1284-1293) on
/// that revision cancels every sibling. Both tests cancel during the arming countdown
/// (ArmCountdownAsync, 1297-1307), i.e. before any provider request; the 5-second countdown
/// never elapses.</summary>
public sealed class ReviseCancellationTests : IAsyncLifetime
{
    private readonly StudioHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    /// <summary>GREEN control (source-confirmed): a revision on a job with its own token source,
    /// cancelled while armed, returns the job to Ready with its marks intact, after exactly one
    /// annotation and zero HTTP sends. Proves the countdown signal and cancel path work in this
    /// harness independently of the red sibling assertion below.</summary>
    [Fact]
    public async Task Control_CancelJob_DuringRevisionCountdown_ReturnsJobToReady_WithoutHttp()
    {
        _h.UseDummyGeminiKey();
        var job = _h.Track(TinyFixtures.ReadyWithMarkedRegion(
            TinyFixtures.Group(), new CancellationTokenSource(), "solo"));
        _h.State.Jobs.Add(job);
        try
        {
            var armed = _h.RevisionArmedSignal(job);
            var revise = _h.Track(_h.State.ReviseJobAsync(job));

            Assert.False(revise.IsCompleted);
            Assert.Equal(1, _h.Js.AnnotationCount);
            Assert.Same(job.RawPng, _h.Js.Annotation(0).SourcePng);
            Assert.Equal(1, _h.Js.Annotation(0).RegionCount);

            _h.Js.Annotation(0).Completion.SetResult(TinyFixtures.Png());
            var countdown = await armed.WaitAsync(HarnessBounds.Signal);
            Assert.InRange(countdown, 1, 5);
            Assert.Equal(JobState.Queued, job.State);

            _h.State.CancelJob(job);
            await revise.WaitAsync(HarnessBounds.Settle);

            Assert.Equal(JobState.Ready, job.State);
            Assert.False(job.CancelRequested);
            Assert.Single(job.Blocks);
            Assert.Equal(1, _h.Js.AnnotationCount);
            Assert.Empty(_h.Js.UnexpectedCalls);
            Assert.Equal(0, _h.Http.Sends);
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }

    /// <summary>RED on current source. Two batch siblings share one live token source; one is
    /// revised, reaches its armed countdown, and is cancelled. The other sibling's token must not
    /// be cancelled. Every assertion before the last one is expected to pass.</summary>
    [Fact]
    public async Task CancelJob_DuringRevisionCountdown_DoesNotCancelBatchSibling()
    {
        _h.UseDummyGeminiKey();
        var group = TinyFixtures.Group();
        var batch = new CancellationTokenSource();
        var revised = _h.Track(TinyFixtures.ReadyWithMarkedRegion(group, batch, "take 1"));
        // The sibling's state does not influence the code under test; Queued represents a later
        // version still waiting in its batch. Its batch loop (RunBatchAsync) is NOT running here,
        // so only its token is observed.
        var sibling = _h.Track(TinyFixtures.Job(group, JobState.Queued, batch, "take 2"));
        _h.State.Jobs.AddRange([sibling, revised]);
        var siblingToken = sibling.Cts.Token;
        try
        {
            Assert.False(siblingToken.IsCancellationRequested); // precondition: batch source live

            var armed = _h.RevisionArmedSignal(revised);
            var revise = _h.Track(_h.State.ReviseJobAsync(revised));
            Assert.False(revise.IsCompleted);
            Assert.Equal(1, _h.Js.AnnotationCount);

            _h.Js.Annotation(0).Completion.SetResult(TinyFixtures.Png());
            await armed.WaitAsync(HarnessBounds.Signal);
            Assert.Equal(JobState.Queued, revised.State);

            _h.State.CancelJob(revised);
            await revise.WaitAsync(HarnessBounds.Settle);

            Assert.Equal(JobState.Ready, revised.State);
            Assert.Equal(1, _h.Js.AnnotationCount);
            Assert.Empty(_h.Js.UnexpectedCalls);
            Assert.Equal(0, _h.Http.Sends); // mandatory: cancelled before any request
            // PREDICTED RED: Assert.False() failure carrying this message; Expected: False, Actual: True
            Assert.False(siblingToken.IsCancellationRequested,
                "Cancelling a revision cancelled its batch sibling's shared token source.");
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }
}
