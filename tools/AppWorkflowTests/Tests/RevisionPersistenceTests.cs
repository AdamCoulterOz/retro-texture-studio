using AppWorkflowTests.Fakes;
using TextureStudio.App.Services;
using Xunit;

namespace AppWorkflowTests;

/// <summary>Revision persistence. <c>ReviseJobAsync</c> (StudioState.cs:4984) archives the RAW
/// provider bytes and points <c>job.SheetFile</c> at them (5066-5067) BEFORE it decodes,
/// composites and attaches the composite (5073-5078). So the job SHOWS the composite in memory
/// but PERSISTS a pointer to the raw reply. <c>CloseJobTab</c> (1317, 1324) then drops the pixels
/// of a Ready job with a SheetFile, and <c>SelectJobAsync</c> (892, reload at 902-914) and a new
/// session (RestoreJobHistory 1197, SyncJobHistory 1158) reload from SheetFile, so the user sees
/// the raw reply. Any fault after the archive also leaves SheetFile on the raw file (and a fault
/// inside AttachSheetPngAsync, 4960-4968, leaves a half-attached sheet).
///
/// Every test opens the seeded fake workspace through the public OpenWorkspaceAsync, opens the
/// seeded Ready job through the public SelectJobAsync, marks the middle pixel, and revises
/// through the public ReviseJobAsync. Each revision that reaches the provider waits out
/// production's real 5 x 1 s arming countdown: ten such cases (about 50 s) plus one cancel
/// case. Line numbers were read from the working tree while another worker was editing it, so
/// they may drift; method names are authoritative.</summary>
public sealed class RevisionPersistenceTests : IAsyncLifetime
{
    private readonly List<RevisionSession> _sessions = [];

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Disposes every session (newest first) even if one fails, so a cleanup problem
    /// is reported alongside — never instead of — the test's own assertion.</summary>
    public async Task DisposeAsync()
    {
        var failures = new List<Exception>();
        for (var i = _sessions.Count - 1; i >= 0; i--)
        {
            try
            {
                await _sessions[i].DisposeAsync();
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }
        if (failures.Count == 1)
        {
            throw failures[0];
        }
        if (failures.Count > 1)
        {
            throw new AggregateException(failures);
        }
    }

    // ---- Success: the composite must be what persists ------------------------------------

    /// <summary>RED on current source. Same session: after a successful revision, close the
    /// job tab (pixels dropped, CloseJobTab:1324) and reopen it (SelectJobAsync reloads
    /// SheetFile). The reopened sheet must be the composite; the raw reply must survive verbatim
    /// in its own file that SheetFile does not point at.</summary>
    [Fact]
    public async Task Revise_ThenCloseAndReopenJobTab_ShowsComposite_AndRawAuditStaysSeparate()
    {
        var store = RevisionSeed.NewStore();
        var (s, job) = await OpenSeededJobAsync(store);
        s.Gemini.Enqueue(RevisionGeminiHandler.ImageReply(RevisionSeed.RawProviderBytes()));

        await ReviseAsync(s, job);

        // The one paid request, as GeminiImageClient built it (passes today).
        var request = Assert.Single(s.Gemini.Requests);
        Assert.True(request.UsedFixtureKey);
        Assert.Contains(RevisionSeed.BlockPrompt, request.Prompt);
        var annotation = Assert.Single(s.Js.Annotations);
        Assert.Equal(RevisionSeed.OriginalBytes(), annotation.SourcePng);
        Assert.Equal("""[{"x":1,"y":0,"w":1,"h":1,"color":"#ff0000"}]""", annotation.RegionsJson);
        Assert.Equal(RevisionFakeImage.Annotated(RevisionSeed.OriginalBytes()), Assert.Single(request.InlineImages));

        // In memory right after Revise (passes today).
        Assert.Equal(JobState.Ready, job.State);
        Assert.Empty(job.Blocks);
        AssertSheet(job, RevisionSeed.ExpectedCompositeBytes(), "right after Revise");
        var rawAudit = AssertSingleRawAudit(store);
        Assert.NotNull(job.SheetFile);

        // Close the tab: a Ready job with a SheetFile drops its pixels (passes today), which is
        // what makes the reopen below a real reload from the store.
        s.State.CloseJobTab(job);
        Assert.DoesNotContain(job, s.State.OpenTabs);
        Assert.Null(job.RawPng);
        await s.State.SelectJobAsync(job).WaitAsync(RevisionWaits.Bound);

        // PREDICTED RED (first failure): displayed pixels are the raw reply, not the composite.
        AssertSheet(job, RevisionSeed.ExpectedCompositeBytes(), "after CloseJobTab + SelectJobAsync");
        AssertSheetFileHoldsComposite(store, job.SheetFile, rawAudit);
        AssertRawAuditVerbatim(store, rawAudit);
        AssertSeedSheetIntact(store);
        Assert.Equal(1, s.Gemini.Sends);
        Assert.Empty(s.Js.UnexpectedCalls);
    }

    /// <summary>RED on current source. Cross session: revise, close the tab, FlushAsync, then
    /// CloseWorkspaceAsync. A brand-new StudioState over the same store reopens the workspace and
    /// the job (SelectJobAsync). It must show the composite, with no HTTP of its own.</summary>
    [Fact]
    public async Task Revise_ThenFlushAndCloseWorkspace_NewSessionReopensComposite()
    {
        var store = RevisionSeed.NewStore();
        var (s1, job) = await OpenSeededJobAsync(store);
        s1.Gemini.Enqueue(RevisionGeminiHandler.ImageReply(RevisionSeed.RawProviderBytes()));

        await ReviseAsync(s1, job);

        AssertSheet(job, RevisionSeed.ExpectedCompositeBytes(), "session 1 right after Revise");
        var rawAudit = AssertSingleRawAudit(store);
        var sheetFile = job.SheetFile;
        Assert.NotNull(sheetFile);
        s1.State.CloseJobTab(job);
        await s1.State.FlushAsync().WaitAsync(RevisionWaits.Bound);
        await s1.State.CloseWorkspaceAsync().WaitAsync(RevisionWaits.Bound);
        Assert.False(s1.Workspace.IsOpen);
        Assert.Equal(1, s1.Gemini.Sends);

        // What session 1 persisted points where the job pointed (passes today).
        var record = Assert.Single(RevisionSeed.ReadProject(store).JobHistory, r => r.Id == RevisionSeed.JobId);
        Assert.Equal(nameof(JobState.Ready), record.State);
        Assert.Equal(sheetFile, record.SheetFile);

        var s2 = NewSession(store);
        await s2.OpenAsync();
        var reopened = s2.Track(Assert.Single(s2.State.Jobs, j => j.Id == RevisionSeed.JobId));
        Assert.NotSame(job, reopened);
        Assert.Equal(JobState.Ready, reopened.State);
        Assert.Equal(sheetFile, reopened.SheetFile);
        Assert.Null(reopened.RawPng);
        await s2.State.SelectJobAsync(reopened).WaitAsync(RevisionWaits.Bound);

        // PREDICTED RED (first failure): the new session shows the raw reply.
        AssertSheet(reopened, RevisionSeed.ExpectedCompositeBytes(), "new session, SelectJobAsync");
        AssertSheetFileHoldsComposite(store, reopened.SheetFile, rawAudit);
        AssertRawAuditVerbatim(store, rawAudit);
        AssertSeedSheetIntact(store);
        Assert.Equal(0, s2.Gemini.Sends);
    }

    // ---- Archive failures: keep the composite, drop any stale pointer --------------------

    /// <summary>RED on current source. All generation-archive writes are refused. The composite must stay in memory, and SheetFile must be null: today
    /// <c>ArchiveRawSheetAsync(...) ?? job.SheetFile</c> keeps the ORIGINAL pointer, so a later
    /// reopen would show the pre-revision sheet.</summary>
    [Fact]
    public async Task Revise_AllArchiveWritesRefused_KeepsCompositeInMemory_AndSheetFileIsNull()
    {
        var store = RevisionSeed.NewStore();
        var raw = RevisionSeed.RawProviderBytes();
        store.RefuseWritesWhere((path, _) => path.StartsWith("generations/", StringComparison.Ordinal));
        var (s, job) = await OpenSeededJobAsync(store);
        s.Gemini.Enqueue(RevisionGeminiHandler.ImageReply(raw));

        await ReviseAsync(s, job);

        Assert.NotEmpty(store.RefusedWrites); // the injected failure really happened
        Assert.Empty(store.PathsWithContent(raw));
        Assert.Equal(JobState.Ready, job.State);
        Assert.Empty(job.Blocks);
        AssertSheet(job, RevisionSeed.ExpectedCompositeBytes(), "after a refused archive writes");
        // PREDICTED RED: Actual is "generations/fixture-original.png".
        AssertSheetFileNull(job, "after a refused archive writes");
        await AssertCompositeSurvivesTabReopenAsync(s, job, "refused archive writes");
        AssertSeedSheetIntact(store);
        Assert.Equal(1, s.Gemini.Sends);
    }

    /// <summary>A failed raw-audit write must not prevent a separately successful composite
    /// archive from becoming the reload target. Raw auditing is already best-effort.</summary>
    [Fact]
    public async Task Revise_RawArchiveWriteRefused_StillPersistsCompositeForReload()
    {
        var store = RevisionSeed.NewStore();
        var raw = RevisionSeed.RawProviderBytes();
        store.RefuseWritesWhere((_, bytes) => bytes.AsSpan().SequenceEqual(raw));
        var (s, job) = await OpenSeededJobAsync(store);
        s.Gemini.Enqueue(RevisionGeminiHandler.ImageReply(raw));
        await ReviseAsync(s, job);
        Assert.NotEmpty(store.RefusedWrites);
        Assert.Empty(store.PathsWithContent(raw));
        Assert.Equal(JobState.Ready, job.State);
        Assert.Empty(job.Blocks);
        AssertSheet(job, RevisionSeed.ExpectedCompositeBytes(), "raw audit unavailable");
        AssertSheetFileHoldsComposite(store, job.SheetFile, "no-raw-audit-file");
        await AssertCompositeSurvivesTabReopenAsync(s, job, "raw audit unavailable");
        AssertSeedSheetIntact(store);
        Assert.Equal(1, s.Gemini.Sends);
    }

    /// <summary>RED on current source. The composite-archive write is refused (matched by
    /// content). The raw audit must still be written verbatim, the composite must stay in
    /// memory, and SheetFile must be null rather than the raw audit (today) or the original.</summary>
    [Fact]
    public async Task Revise_CompositeArchiveWriteRefused_KeepsCompositeInMemory_AndSheetFileIsNull()
    {
        var store = RevisionSeed.NewStore();
        var composite = RevisionSeed.ExpectedCompositeBytes();
        store.RefuseWritesWhere((_, bytes) => bytes.AsSpan().SequenceEqual(composite));
        var (s, job) = await OpenSeededJobAsync(store);
        s.Gemini.Enqueue(RevisionGeminiHandler.ImageReply(RevisionSeed.RawProviderBytes()));

        await ReviseAsync(s, job);

        Assert.Equal(JobState.Ready, job.State);
        Assert.Empty(job.Blocks);
        AssertSheet(job, composite, "after a refused composite archive write");
        var rawAudit = AssertSingleRawAudit(store);
        Assert.Empty(store.PathsWithContent(composite));
        // PREDICTED RED: Actual is the raw audit path generations/<stamp>-fixture-sheet-rev.png.
        AssertSheetFileNull(job, "after a refused composite archive write");
        Assert.NotEmpty(store.RefusedWrites); // a composite archive write was attempted
        await AssertCompositeSurvivesTabReopenAsync(s, job, "refused composite archive write");
        AssertRawAuditVerbatim(store, rawAudit);
        AssertSeedSheetIntact(store);
        Assert.Equal(1, s.Gemini.Sends);
    }

    // ---- Post-provider interop faults: all-or-nothing --------------------------------------

    /// <summary>RED on current source, all four rows. The provider replies successfully, then
    /// one browser step faults (armed at the moment the canned reply is returned, so the
    /// earlier SelectJobAsync calls are unaffected). The revision must leave the job exactly as
    /// it was: original RawPng, SheetFile, dimensions, preview and marked Blocks.
    /// Predicted first failures: decodePng/encodePng → SheetFile (already re-pointed at the raw
    /// audit); imageSize/pngPreviewDataUrl → RawPng (AttachSheetPngAsync assigned the composite
    /// before the faulting call).</summary>
    [Theory]
    [InlineData(RevisionJsRuntime.DecodePng)]
    [InlineData(RevisionJsRuntime.EncodePng)]
    [InlineData(RevisionJsRuntime.ImageSize)]
    [InlineData(RevisionJsRuntime.PreviewDataUrl)]
    public async Task Revise_PostProviderInteropFault_LeavesOriginalSheetAtomically(string faultingCall)
    {
        var store = RevisionSeed.NewStore();
        var (s, job) = await OpenSeededJobAsync(store);
        s.Gemini.Enqueue(RevisionGeminiHandler.ImageReply(RevisionSeed.RawProviderBytes()));
        s.Gemini.AfterReply = () => s.Js.ArmFault(faultingCall);

        await ReviseAsync(s, job);

        Assert.Equal(1, s.Gemini.Sends);
        Assert.Contains(faultingCall, s.Js.TriggeredFaults); // the injected failure really happened
        AssertOriginalPreserved(job, $"after a {faultingCall} fault following the provider reply");
        AssertSeedSheetIntact(store);
    }

    // ---- Controls (green today) ----------------------------------------------------------

    /// <summary>GREEN control. A Gemini 400 is not transient (ApiErrorClassifier), so there is
    /// exactly one request, no retry delay, nothing archived, and the job is left as it was.</summary>
    [Fact]
    public async Task Control_Gemini400_IsNotRetried_AndLeavesOriginalSheet()
    {
        var store = RevisionSeed.NewStore();
        var (s, job) = await OpenSeededJobAsync(store);
        s.Gemini.Enqueue(RevisionGeminiHandler.BadRequest());

        await ReviseAsync(s, job);

        Assert.Equal(1, s.Gemini.Sends);
        Assert.Single(s.Gemini.Requests);
        AssertOriginalPreserved(job, "after a Gemini 400");
        Assert.DoesNotContain(store.WriteLog, p => p.StartsWith("generations/", StringComparison.Ordinal));
        Assert.Contains("Gemini API 400", s.State.Banner);
        AssertSeedSheetIntact(store);
    }

    /// <summary>GREEN control. Cancelled during the arming countdown: zero HTTP sends, nothing
    /// archived, job left as it was. No countdown wait: cancels on the first armed tick.</summary>
    [Fact]
    public async Task Control_CancelDuringArmingCountdown_MakesNoHttpRequest_AndLeavesOriginalSheet()
    {
        var store = RevisionSeed.NewStore();
        var (s, job) = await OpenSeededJobAsync(store);

        var armed = s.ArmedSignal(job);
        var revise = s.Track(s.State.ReviseJobAsync(job));
        var countdown = await armed.WaitAsync(RevisionWaits.Bound);
        Assert.InRange(countdown, 1, 5);
        s.State.CancelJob(job);
        await revise.WaitAsync(RevisionWaits.Bound);

        Assert.Equal(0, s.Gemini.Sends);
        AssertOriginalPreserved(job, "after cancelling during the arming countdown");
        Assert.DoesNotContain(store.WriteLog, p => p.StartsWith("generations/", StringComparison.Ordinal));
        AssertSeedSheetIntact(store);
    }

    // ---- Helpers ---------------------------------------------------------------------------

    private RevisionSession NewSession(RevisionFakeStore store)
    {
        var session = new RevisionSession(store);
        _sessions.Add(session);
        return session;
    }

    /// <summary>Open the seeded workspace and job through the public API, assert the seeded
    /// starting point, then mark the middle pixel.</summary>
    private async Task<(RevisionSession Session, GenerationJob Job)> OpenSeededJobAsync(RevisionFakeStore store)
    {
        var s = NewSession(store);
        await s.OpenAsync();
        Assert.Equal(RevisionSeed.FixtureKey, s.State.ApiKey); // came from the fake wsRead only
        Assert.True(s.State.HasProviderCredential);
        var job = s.Track(Assert.Single(s.State.Jobs, j => j.Id == RevisionSeed.JobId));
        Assert.Equal(JobState.Ready, job.State);
        Assert.Equal(RevisionSeed.OriginalSheetPath, job.SheetFile);
        Assert.Null(job.RawPng);

        await s.State.SelectJobAsync(job).WaitAsync(RevisionWaits.Bound);

        AssertSheet(job, RevisionSeed.OriginalBytes(), "precondition: seeded job opened");
        Assert.Empty(job.Blocks);
        RevisionSeed.MarkMiddle(job);
        Assert.Empty(s.Js.UnexpectedCalls);
        Assert.Equal(0, s.Gemini.Sends);
        return (s, job);
    }

    private static async Task ReviseAsync(RevisionSession s, GenerationJob job) =>
        await s.Track(s.State.ReviseJobAsync(job)).WaitAsync(RevisionWaits.Bound);

    /// <summary>The displayed sheet: pixels (readable diff first), exact bytes, preview and
    /// dimensions.</summary>
    private static void AssertSheet(GenerationJob job, byte[] expected, string where)
    {
        Same($"{where}: job.RawPng pixels",
            RevisionFakeImage.Describe(expected), RevisionFakeImage.Describe(job.RawPng));
        Assert.Equal(expected, job.RawPng);
        Same($"{where}: job.PreviewUrl", RevisionFakeImage.Preview(expected), job.PreviewUrl);
        Assert.Equal(RevisionSeed.Width, job.SheetWidth);
        Assert.Equal(RevisionSeed.Height, job.SheetHeight);
    }

    private static void AssertOriginalPreserved(GenerationJob job, string where)
    {
        Assert.Equal(JobState.Ready, job.State);
        AssertSheet(job, RevisionSeed.OriginalBytes(), where);
        Same($"{where}: job.SheetFile", RevisionSeed.OriginalSheetPath, job.SheetFile);
        var block = Assert.Single(job.Blocks);
        Assert.Equal(RevisionSeed.BlockPrompt, block.Prompt);
        Assert.Equal(RevisionSeed.MarkedRegion(), Assert.Single(block.Regions));
    }

    private static void AssertSheetFileNull(GenerationJob job, string where) =>
        Assert.True(job.SheetFile is null,
            $"{where}: job.SheetFile must be null (no stale pointer).\nExpected: <null>\nActual:   {job.SheetFile}");

    /// <summary>Exactly one stored file holds the raw provider bytes, under generations/.</summary>
    private static string AssertSingleRawAudit(RevisionFakeStore store)
    {
        var path = Assert.Single(store.PathsWithContent(RevisionSeed.RawProviderBytes()));
        Assert.StartsWith("generations/", path);
        return path;
    }

    private static void AssertRawAuditVerbatim(RevisionFakeStore store, string rawAudit) =>
        Assert.Equal(RevisionSeed.RawProviderBytes(), store.Peek(rawAudit));

    private static void AssertSheetFileHoldsComposite(RevisionFakeStore store, string? sheetFile, string rawAudit)
    {
        Assert.NotNull(sheetFile);
        Assert.NotEqual(rawAudit, sheetFile);
        Assert.NotEqual(RevisionSeed.OriginalSheetPath, sheetFile);
        var stored = store.Peek(sheetFile);
        Same($"stored bytes at SheetFile '{sheetFile}'",
            RevisionFakeImage.Describe(RevisionSeed.ExpectedCompositeBytes()), RevisionFakeImage.Describe(stored));
        Assert.Equal(RevisionSeed.ExpectedCompositeBytes(), stored);
    }

    /// <summary>With no SheetFile, CloseJobTab keeps the pixels (1324) and SelectJobAsync does
    /// not reload (902), so the composite is still what the reopened tab shows.</summary>
    private static async Task AssertCompositeSurvivesTabReopenAsync(RevisionSession s, GenerationJob job, string what)
    {
        s.State.CloseJobTab(job);
        await s.State.SelectJobAsync(job).WaitAsync(RevisionWaits.Bound);
        AssertSheet(job, RevisionSeed.ExpectedCompositeBytes(), $"after {what}, then CloseJobTab + SelectJobAsync");
    }

    private static void AssertSeedSheetIntact(RevisionFakeStore store) =>
        Assert.Equal(RevisionSeed.OriginalBytes(), store.Peek(RevisionSeed.OriginalSheetPath));

    private static void Same(string what, string expected, string? actual) =>
        Assert.True(expected == actual, $"{what}\nExpected: {expected}\nActual:   {actual ?? "<null>"}");
}
