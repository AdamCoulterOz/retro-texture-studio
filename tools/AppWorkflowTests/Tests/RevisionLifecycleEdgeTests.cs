using AppWorkflowTests.Fakes;
using TextureStudio.App.Services;
using Xunit;

namespace AppWorkflowTests;

/// <summary>Edges of the revision lifecycle AFTER the StudioState lifecycle fixes, through public
/// methods only. Source facts relied on (src/TextureStudio.App/Services/StudioState.cs, current):
/// <list type="bullet">
/// <item>4987-4992: <c>ReviseJobAsync</c> refuses any non-Ready job before anything else.</item>
/// <item>5013-5017: it then claims the job BEFORE its first await — a fresh <c>Cts</c>,
///   <c>CancelRequested=false</c>, <c>NotificationDismissed=false</c>, <c>Countdown=0</c>,
///   <c>State=Queued</c> — never cancelling or disposing the previous source.</item>
/// <item>5024: the annotation await is inside the <c>try</c>. <c>ImageCodec.AnnotatePngAsync</c>
///   passes no token, so a cancel does NOT release the parked annotation; the test does.</item>
/// <item>5027: <c>job.Cts.Token.ThrowIfCancellationRequested()</c> sits between the annotation and
///   <c>ArmCountdownAsync</c> (1297-1307, which sets <c>Countdown=5</c> and raises OnChange).</item>
/// <item>5087-5090: any other exception is caught ("revision failed"); 5091-5104: every exit
///   returns the job to Ready, leaving <c>Cts</c>, <c>Countdown</c>, marks and RawPng alone.</item>
/// <item>1284-1293: <c>CancelJob</c> acts on Queued/Running only.</item>
/// <item>5145-5170: <c>ResetSessionState</c> cancels Queued/Running sources BEFORE <c>Jobs.Clear()</c>.</item>
/// </list>
/// "Never armed" is observed through <see cref="StudioHarness.RevisionArmedSignal"/>: it completes
/// synchronously inside <c>Notify</c> the moment a job is Queued with a positive countdown, so if
/// the countdown had ever been published the signal would already be complete when the revise
/// task finishes. Every HTTP send is refused and counted; every await is bounded; nothing sleeps
/// and no 5-second countdown is ever allowed to elapse.</summary>
public sealed class RevisionLifecycleEdgeTests : IAsyncLifetime
{
    private readonly StudioHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    private const string AnnotationNotTokenBound =
        "Precondition: the revision must still be parked on the held annotation after the cancel " +
        "(ImageCodec.AnnotatePngAsync passes no token). If this changes, releasing the annotation " +
        "no longer exercises the post-annotation cancellation check and this test must be revisited.";

    /// <summary>Cancel lands while the annotation is pending; the annotation then returns bytes.
    /// The post-annotation check must stop the revision before the countdown or any request.</summary>
    [Fact]
    public async Task CancelJob_WhileAnnotationPending_ThenAnnotationReturns_NeverArmsOrSends_AndReturnsReady()
    {
        _h.UseDummyGeminiKey();
        var job = _h.Track(TinyFixtures.ReadyWithMarkedRegion(
            TinyFixtures.Group(), new CancellationTokenSource(), "cancel during annotation"));
        _h.State.Jobs.Add(job);
        var sheet = job.RawPng;
        try
        {
            var armed = _h.RevisionArmedSignal(job);
            var revise = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.Equal(JobState.Queued, job.State); // claimed before the annotation await
            Assert.Equal(1, _h.Js.AnnotationCount);
            var revisionCts = job.Cts;

            _h.State.CancelJob(job);
            Assert.True(job.CancelRequested);
            Assert.True(revisionCts.IsCancellationRequested);
            Assert.False(revise.IsCompleted, AnnotationNotTokenBound);

            _h.Js.Annotation(0).Completion.SetResult(TinyFixtures.Png());
            await revise.WaitAsync(HarnessBounds.Settle);

            Assert.False(armed.IsCompleted, "The arming countdown was published after a cancel.");
            Assert.Equal(0, job.Countdown);
            Assert.Equal(JobState.Ready, job.State);
            Assert.False(job.CancelRequested);
            Assert.Same(sheet, job.RawPng);
            Assert.Single(job.Blocks);
            Assert.Empty(job.Prompts); // the provider prompt is built only after the slot is taken
            Assert.Equal(1, _h.Js.CallCount);
            Assert.Empty(_h.Js.UnexpectedCalls);
            Assert.Equal(0, _h.Http.Sends);
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }

    /// <summary>The workspace closes while the annotation is pending; the annotation then returns
    /// bytes. The forgotten revision must not arm, send, or reappear in the session's lists. Its
    /// final State is deliberately NOT asserted: what a forgotten job's state should read is not
    /// established by the source.</summary>
    [Fact]
    public async Task CloseWorkspace_WhileAnnotationPending_ThenAnnotationReturns_DoesNotResurrectOrSend()
    {
        _h.UseDummyGeminiKey();
        var job = _h.Track(TinyFixtures.ReadyWithMarkedRegion(
            TinyFixtures.Group(), new CancellationTokenSource(), "close during annotation"));
        _h.State.Jobs.Add(job);
        _h.State.OpenTabs.Add(job);
        _h.State.ActiveJob = job;
        try
        {
            var armed = _h.RevisionArmedSignal(job);
            var revise = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.Equal(JobState.Queued, job.State);
            Assert.Equal(1, _h.Js.AnnotationCount);
            var revisionCts = job.Cts;

            await _h.State.CloseWorkspaceAsync().WaitAsync(HarnessBounds.Settle);

            Assert.True(revisionCts.IsCancellationRequested,
                "Closing the workspace did not cancel the claimed (Queued) revision.");
            Assert.Empty(_h.State.Jobs);
            Assert.False(revise.IsCompleted, AnnotationNotTokenBound);

            _h.Js.Annotation(0).Completion.SetResult(TinyFixtures.Png());
            await revise.WaitAsync(HarnessBounds.Settle);

            Assert.DoesNotContain(job, _h.State.Jobs);
            Assert.Empty(_h.State.Jobs);
            Assert.Empty(_h.State.OpenTabs);
            Assert.Null(_h.State.ActiveJob);
            Assert.False(armed.IsCompleted, "A revision forgotten by the close armed its countdown.");
            Assert.Equal(0, job.Countdown);
            Assert.Empty(job.Prompts);
            Assert.False(_h.Workspace.IsOpen);
            Assert.Equal(1, _h.Js.CallCount);
            Assert.Empty(_h.Js.UnexpectedCalls);
            Assert.Equal(0, _h.Http.Sends);
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }

    /// <summary>Two batch siblings share one live source. Round 1: the revision is cancelled in
    /// the ANNOTATION window (the existing ReviseCancellationTests cover the countdown window).
    /// Round 2: the job now carries that previously cancelled revision source, and a new revision
    /// must still arm on a fresh one; it is then cancelled in its countdown. The sibling's token,
    /// state and listing are untouched throughout.</summary>
    [Fact]
    public async Task CancelledRevisionSource_PermitsFreshRevision_AndNeitherCancelReachesBatchSibling()
    {
        _h.UseDummyGeminiKey();
        var group = TinyFixtures.Group();
        var batch = new CancellationTokenSource();
        var revised = _h.Track(TinyFixtures.ReadyWithMarkedRegion(group, batch, "take 1"));
        // Its batch loop is not running here; only its token, state and listing are observed.
        var sibling = _h.Track(TinyFixtures.Job(group, JobState.Queued, batch, "take 2"));
        _h.State.Jobs.AddRange([sibling, revised]);
        var siblingToken = sibling.Cts.Token;
        try
        {
            var armed = _h.RevisionArmedSignal(revised);

            // Round 1: cancel while the annotation is pending.
            var first = _h.Track(_h.State.ReviseJobAsync(revised));
            var firstCts = revised.Cts;
            Assert.NotSame(batch, firstCts);
            _h.State.CancelJob(revised);
            Assert.True(firstCts.IsCancellationRequested);
            Assert.False(siblingToken.IsCancellationRequested,
                "Cancelling a revision during annotation cancelled its batch sibling's token.");
            Assert.False(first.IsCompleted, AnnotationNotTokenBound);

            _h.Js.Annotation(0).Completion.SetResult(TinyFixtures.Png());
            await first.WaitAsync(HarnessBounds.Settle);
            Assert.Equal(JobState.Ready, revised.State);
            Assert.False(armed.IsCompleted, "Round 1 armed its countdown after a cancel.");

            // Round 2: the job's current source is round 1's cancelled one (finally keeps it).
            Assert.Same(firstCts, revised.Cts);
            var second = _h.Track(_h.State.ReviseJobAsync(revised));
            var secondCts = revised.Cts;
            Assert.NotSame(firstCts, secondCts);
            Assert.NotSame(batch, secondCts);
            Assert.False(secondCts.IsCancellationRequested);
            Assert.Equal(2, _h.Js.AnnotationCount);

            _h.Js.Annotation(1).Completion.SetResult(TinyFixtures.Png());
            var countdown = await armed.WaitAsync(HarnessBounds.Signal);
            Assert.InRange(countdown, 1, 5);
            Assert.Equal(JobState.Queued, revised.State);

            _h.State.CancelJob(revised);
            await second.WaitAsync(HarnessBounds.Settle);

            Assert.Equal(JobState.Ready, revised.State);
            Assert.True(secondCts.IsCancellationRequested);
            Assert.False(siblingToken.IsCancellationRequested,
                "Cancelling a revision during its countdown cancelled its batch sibling's token.");
            Assert.Equal(JobState.Queued, sibling.State);
            Assert.False(sibling.CancelRequested);
            Assert.Contains(sibling, _h.State.Jobs);
            Assert.Equal(2, _h.Js.CallCount);
            Assert.Empty(_h.Js.UnexpectedCalls);
            Assert.Equal(0, _h.Http.Sends);
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }

    /// <summary>Every non-Ready state is refused synchronously, before any interop, and claims
    /// nothing. Marks, sheet bytes and the dummy key are all present, so the state guard is the
    /// only reason left to refuse. Countdown / CancelRequested / NotificationDismissed carry
    /// sentinel values that the claim would reset.</summary>
    [Theory]
    [InlineData(JobState.Queued)]
    [InlineData(JobState.Running)]
    [InlineData(JobState.Placing)]
    [InlineData(JobState.Failed)]
    [InlineData(JobState.Done)]
    [InlineData(JobState.Cancelled)]
    [InlineData(JobState.Interrupted)]
    public async Task ReviseJobAsync_OnNonReadyJob_IsRejectedBeforeAnnotation_AndClaimsNothing(JobState state)
    {
        _h.UseDummyGeminiKey();
        var ownSource = new CancellationTokenSource();
        var job = _h.Track(TinyFixtures.ReadyWithMarkedRegion(TinyFixtures.Group(), ownSource, state.ToString()));
        job.State = state;
        job.Countdown = 3;
        job.CancelRequested = true;
        job.NotificationDismissed = true;
        var sheet = job.RawPng;
        try
        {
            var revise = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.True(revise.IsCompletedSuccessfully, "A non-Ready revise must be refused synchronously.");
            await revise.WaitAsync(HarnessBounds.Settle);

            Assert.Equal(state, job.State);
            Assert.Same(ownSource, job.Cts);
            Assert.False(ownSource.IsCancellationRequested);
            Assert.Equal(3, job.Countdown);
            Assert.True(job.CancelRequested);
            Assert.True(job.NotificationDismissed);
            Assert.Same(sheet, job.RawPng);
            Assert.Single(job.Blocks);
            Assert.Empty(job.Prompts);
            Assert.StartsWith("⚠", _h.State.Banner);
            Assert.Contains("busy", _h.State.Banner);
            Assert.Equal(0, _h.Js.CallCount);
            Assert.Equal(0, _h.Http.Sends);
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }

    /// <summary>A second Revise on a job whose own revision is pending — first during the
    /// annotation, then during the armed countdown — is refused without replacing the pending
    /// revision's token source, so the pending revision still arms and is still cancellable.</summary>
    [Fact]
    public async Task ReviseJobAsync_WhileOwnRevisionPending_IsRejected_AndPendingRevisionStillArmsAndCancels()
    {
        _h.UseDummyGeminiKey();
        var job = _h.Track(TinyFixtures.ReadyWithMarkedRegion(
            TinyFixtures.Group(), new CancellationTokenSource(), "owned pending"));
        _h.State.Jobs.Add(job);
        try
        {
            var armed = _h.RevisionArmedSignal(job);
            var owner = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.False(owner.IsCompleted);
            Assert.Equal(JobState.Queued, job.State);
            var ownedCts = job.Cts;

            var duringAnnotation = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.True(duringAnnotation.IsCompletedSuccessfully);
            Assert.Equal(1, _h.Js.AnnotationCount);
            Assert.Same(ownedCts, job.Cts);
            Assert.False(ownedCts.IsCancellationRequested);
            Assert.Equal(JobState.Queued, job.State);
            Assert.StartsWith("⚠", _h.State.Banner);
            Assert.Contains("busy", _h.State.Banner);
            Assert.False(owner.IsCompleted);

            _h.Js.Annotation(0).Completion.SetResult(TinyFixtures.Png());
            var countdown = await armed.WaitAsync(HarnessBounds.Signal);
            Assert.InRange(countdown, 1, 5);

            var duringCountdown = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.True(duringCountdown.IsCompletedSuccessfully);
            Assert.Equal(1, _h.Js.AnnotationCount);
            Assert.Same(ownedCts, job.Cts);
            Assert.Equal(JobState.Queued, job.State);
            Assert.InRange(job.Countdown, 1, 5); // a claim would have reset it to 0

            _h.State.CancelJob(job);
            await owner.WaitAsync(HarnessBounds.Settle);

            Assert.True(ownedCts.IsCancellationRequested);
            Assert.Equal(JobState.Ready, job.State);
            Assert.Single(job.Blocks);
            Assert.Equal(1, _h.Js.CallCount);
            Assert.Empty(_h.Js.UnexpectedCalls);
            Assert.Equal(0, _h.Http.Sends);
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }

    /// <summary>The annotation faults after the claim. The fault is caught (not escaped), the
    /// claim is fully undone — Ready, not cancelling, never armed — the marks and sheet bytes are
    /// exactly as before, and a retry is accepted on a fresh source and reaches its countdown.</summary>
    [Fact]
    public async Task AnnotationFailure_UndoesClaim_LeavesMarksAndPixels_AndRetryArmsOnFreshSource()
    {
        _h.UseDummyGeminiKey();
        var job = _h.Track(TinyFixtures.ReadyWithMarkedRegion(
            TinyFixtures.Group(), new CancellationTokenSource(), "annotation fails"));
        _h.State.Jobs.Add(job);
        var sheet = job.RawPng!;
        var sheetBytes = sheet.ToArray();
        var block = job.Blocks[0];
        var prompt = block.Prompt;
        var region = block.Regions[0];
        try
        {
            var armed = _h.RevisionArmedSignal(job);
            var failing = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.Equal(JobState.Queued, job.State);
            var failedCts = job.Cts;
            Assert.Equal(1, _h.Js.AnnotationCount);

            _h.Js.Annotation(0).Completion.SetException(new ScriptedAnnotationFailure());
            // Throws (failing the test) if the fault escapes; current source catches it.
            await failing.WaitAsync(HarnessBounds.Settle);

            Assert.Equal(JobState.Ready, job.State);
            Assert.False(job.CancelRequested);
            Assert.False(armed.IsCompleted, "A failed annotation still armed the countdown.");
            Assert.Equal(0, job.Countdown);
            Assert.Null(job.RetryNote);
            Assert.Null(job.AttemptDeadline);
            Assert.Same(sheet, job.RawPng);
            Assert.Equal(sheetBytes, job.RawPng);
            Assert.Same(block, Assert.Single(job.Blocks));
            Assert.Equal(prompt, block.Prompt);
            Assert.Equal(region, Assert.Single(block.Regions));
            Assert.Empty(job.Prompts);
            Assert.Null(job.SheetFile);
            Assert.Contains("revision failed", _h.State.Banner);
            Assert.Equal(0, _h.Http.Sends);

            var retry = _h.Track(_h.State.ReviseJobAsync(job));
            Assert.NotSame(failedCts, job.Cts);
            var retryCts = job.Cts;
            Assert.Equal(2, _h.Js.AnnotationCount);
            Assert.Same(sheet, _h.Js.Annotation(1).SourcePng);
            Assert.Equal(1, _h.Js.Annotation(1).RegionCount);
            Assert.False(retry.IsCompleted);

            _h.Js.Annotation(1).Completion.SetResult(TinyFixtures.Png());
            var countdown = await armed.WaitAsync(HarnessBounds.Signal);
            Assert.InRange(countdown, 1, 5);
            Assert.Equal(JobState.Queued, job.State);

            _h.State.CancelJob(job);
            await retry.WaitAsync(HarnessBounds.Settle);

            Assert.True(retryCts.IsCancellationRequested);
            Assert.False(failedCts.IsCancellationRequested);
            Assert.Equal(JobState.Ready, job.State);
            Assert.Same(block, Assert.Single(job.Blocks));
            Assert.Same(sheet, job.RawPng);
            Assert.Equal(sheetBytes, job.RawPng);
            Assert.Equal(2, _h.Js.CallCount);
            Assert.Empty(_h.Js.UnexpectedCalls);
            Assert.Equal(0, _h.Http.Sends);
        }
        finally
        {
            await _h.ReleaseAndDrainAsync();
        }
    }

    private sealed class ScriptedAnnotationFailure()
        : Exception("AppWorkflowTests: scripted annotatePng failure (revision lifecycle edge).");
}
