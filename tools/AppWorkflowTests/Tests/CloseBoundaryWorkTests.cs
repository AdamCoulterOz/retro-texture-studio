using System.Collections.Concurrent;
using System.Text.Json;
using AppWorkflowTests.Fakes;
using TextureStudio.App.Services;
using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace AppWorkflowTests;

/// <summary>Work that starts, or resumes, across <c>CloseWorkspaceAsync</c>. This runs on the
/// REAL StudioState (linked, net10) through public members only: <c>OpenWorkspaceAsync</c>,
/// <c>CloseWorkspaceAsync</c>, <c>FlushAsync</c>, <c>ReviseJobAsync</c>,
/// <c>CreateImportJobAsync</c>, <c>ApplySliceAsync</c>, <c>SelectJobAsync</c>, <c>Jobs</c>,
/// <c>Project</c>, <c>ApiKey</c>, <c>HasRedraw</c>, <c>FileNameFor</c>. There is no reflection
/// and no copied production code.
///
/// Source facts these rest on (StudioState.cs as read for this file):
/// <list type="bullet">
/// <item><c>CloseWorkspaceCoreAsync</c> sets <c>_closingWorkspace</c>, calls
/// <c>CancelActiveWork</c> (Queued/Running tokens only), settles the debounce, then holds the
/// write gate across the final <c>project.json</c> write, <c>workspace.Close()</c> and
/// <c>_sessionEpoch++</c>. After that, <c>ResetSessionState</c> replaces <c>Project</c> and
/// clears <c>Jobs</c> and the redraw cache.</item>
/// <item><c>_closingWorkspace</c> is read ONLY by <c>ScheduleAutoSave</c>. Nothing else
/// refuses new work while the final write is held, and nothing re-checks the epoch after an
/// await in Revise / Import / Apply.</item>
/// <item>The fake's JS root is never cleared by a C# close (as in interop.js), so a resumed
/// write after close still lands in the old folder.</item>
/// </list>
///
/// PREDICTED on current source. These were NOT executed in this authoring session (no build or
/// run was allowed), so every outcome below is a source-reading hypothesis:
/// 3 GREEN (close-cancel ordering, revise control, import control) and 5 RED (revise while
/// the final write is held, revise on a stale job after close, import resumed after close,
/// apply resumed after close, revision in flight persisted as Interrupted).</summary>
public sealed class CloseBoundaryWorkTests : IAsyncLifetime
{
    private const string OriginalSheet = "generations/close-boundary-original.png";
    private const string WallOne = "w1";
    private const string WallTwo = "w2";

    private readonly CloseBoundaryHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    // ------------------------------------------------------------------------------------
    // Shared setup
    // ------------------------------------------------------------------------------------

    /// <summary>Open the seeded folder A (one group with a tile key, so the loader keeps it),
    /// optionally with extra files, then settle the load's debounce. With
    /// <paramref name="withFixtureKey"/>, the fixture literal is set through the public
    /// <c>ApiKey</c> setter BEFORE the open, while closed, so nothing is written or read for
    /// it.</summary>
    private async Task<TileGroup> OpenAAsync(
        bool withFixtureKey, IReadOnlyDictionary<string, byte[]>? extraFiles = null)
    {
        var files = ProjectFolderA();
        foreach (var (path, bytes) in extraFiles ?? new Dictionary<string, byte[]>())
        {
            files[path] = bytes;
        }
        _h.Store.AddFolder(FolderA, files);
        if (withFixtureKey)
        {
            Assert.False(_h.Workspace.IsOpen);
            _h.State.ApiKey = RevisionSeed.FixtureKey;
            Assert.Equal(0, _h.Store.CallCount); // PersistApiKeyAsync returned before any interop
        }
        await _h.OpenByPickAsync(FolderA);
        await _h.SettleAutosaveAsync();
        Assert.Equal(withFixtureKey, _h.State.HasProviderCredential);
        Assert.Null(_h.Store.ReadFile(FolderA, StudioState.ApiKeyFileName));
        var group = _h.State.ActiveGroup;
        Assert.NotNull(group);
        Assert.Equal(GroupA, group.Name);
        return group;
    }

    private static GenerationJob Job(TileGroup group, JobState state, string label) =>
        new()
        {
            Kind = "generate",
            Group = group,
            Manifest = Manifest(),
            State = state,
            VariantLabel = label,
        };

    /// <summary>A Ready job whose sheet is the FAKE 3x1 original, with one red block on the
    /// middle pixel. This is everything ReviseJobAsync checks before it claims.</summary>
    private static GenerationJob MarkedReadyJob(TileGroup group, string? sheetFile)
    {
        var job = new GenerationJob
        {
            Kind = "generate",
            Group = group,
            Manifest = RevisionSeed.Manifest(),
            State = JobState.Ready,
            VariantLabel = "close-boundary-review",
            RawPng = RevisionSeed.OriginalBytes(),
            SheetFile = sheetFile,
            SheetWidth = RevisionSeed.Width,
            SheetHeight = RevisionSeed.Height,
        };
        RevisionSeed.MarkMiddle(job);
        return job;
    }

    private static byte[] ImportSheet() =>
        RevisionFakeImage.Encode(2, 1, RevisionFakeImage.Rgba((1, 2, 3, 255), (4, 5, 6, 255)));

    private static bool IsImportArchive(string path) =>
        path.StartsWith("generations/", StringComparison.Ordinal) &&
        path.EndsWith("-import.png", StringComparison.Ordinal);

    private static SlicePlacement WallPlacement(string key, byte shade) =>
        new()
        {
            TileKey = key,
            Keyed = new RgbaImage(1, 1, [shade, shade, shade, 255]),
            IsSprite = false,
        };

    /// <summary>Cleanup only. Swallows the workflow's outcome. A task that does not settle is
    /// reported by the harness as a leak.</summary>
    private static async Task SettleQuietlyAsync(Task? task)
    {
        if (task is null)
        {
            return;
        }
        try
        {
            await task.WaitAsync(WorkspaceBounds.Settle);
        }
        catch
        {
            // Asserted (or deliberately not) by the test itself.
        }
    }

    private static string Report(string headline, List<string> findings) =>
        headline + Environment.NewLine + string.Join(Environment.NewLine, findings.Select(f => " - " + f));

    private sealed record ReviseObservation(
        int Annotations, JobState StateAfterCall, bool FreshClaim, int Countdown, bool Credential);

    private List<string> ReviseFindings(ReviseObservation o)
    {
        var findings = new List<string>();
        if (o.Annotations != 0)
        {
            findings.Add($"{o.Annotations} annotatePng call(s) started (the revision ran its first await)");
        }
        if (o.FreshClaim)
        {
            findings.Add("the job was claimed: job.Cts was replaced by a fresh CancellationTokenSource");
        }
        if (o.StateAfterCall != JobState.Ready)
        {
            findings.Add($"the job moved to {o.StateAfterCall} as soon as ReviseJobAsync was called");
        }
        if (o.Countdown != 0)
        {
            findings.Add($"a countdown was armed ({o.Countdown})");
        }
        if (_h.Http.Sends != 0)
        {
            findings.Add($"{_h.Http.Sends} HTTP send(s)");
        }
        return findings;
    }

    // ------------------------------------------------------------------------------------
    // 1. Close cancels live job tokens BEFORE the final project write starts.
    // ------------------------------------------------------------------------------------

    /// <summary>PREDICTED GREEN (a control). This uses an OPEN workspace with the final
    /// <c>project.json</c> write held. <c>CloseWorkspaceJobTests</c> runs closed, so it cannot see
    /// this order. A token callback records, at the instant of cancellation, whether the final
    /// write had started, whether the job was still listed and whether the workspace was still
    /// open. All of that comes from <c>CancelActiveWork</c> running before
    /// <c>SettlePendingAutoSaveAsync</c> and the gate.</summary>
    [Fact]
    public async Task Control_Close_CancelsQueuedAndRunningTokens_BeforeFinalProjectWriteStarts()
    {
        var group = await OpenAAsync(withFixtureKey: false);
        var queued = Job(group, JobState.Queued, "close-queued");
        var running = Job(group, JobState.Running, "close-running");
        _h.State.Jobs.AddRange([queued, running]);

        var hold = _h.Store.HoldNextWrite(ProjectFile);
        var seen = new ConcurrentQueue<(string Label, bool FinalWriteStarted, bool Listed, bool Open)>();
        var registrations = new[] { queued, running }
            .Select(job => job.Cts.Token.Register(() => seen.Enqueue((
                job.VariantLabel!, hold.Started.IsCompleted, _h.State.Jobs.Contains(job), _h.Workspace.IsOpen))))
            .ToList();
        Task? close = null;
        try
        {
            Assert.False(queued.Cts.IsCancellationRequested); // precondition
            Assert.False(running.Cts.IsCancellationRequested);

            close = _h.Track(_h.State.CloseWorkspaceAsync());
            var finalWrite = await hold.Started.WaitAsync(WorkspaceBounds.Signal);

            Assert.Equal(FolderA, finalWrite.Folder);
            Assert.False(close.IsCompleted, "Close should be parked in its final project.json write.");
            Assert.True(_h.Workspace.IsOpen);
            Assert.True(queued.Cts.IsCancellationRequested, "queued token still live when the final write started");
            Assert.True(running.Cts.IsCancellationRequested, "running token still live when the final write started");
            Assert.True(queued.CancelRequested);
            Assert.True(running.CancelRequested);

            var observed = seen.ToArray();
            Assert.Equal(2, observed.Length);
            Assert.All(observed, o =>
            {
                Assert.False(o.FinalWriteStarted, $"'{o.Label}' was cancelled only after the final write started");
                Assert.True(o.Listed, $"'{o.Label}' was cancelled after it had been forgotten");
                Assert.True(o.Open, $"'{o.Label}' was cancelled after the workspace closed");
            });

            hold.Release();
            await close.WaitAsync(WorkspaceBounds.Settle);
            Assert.False(_h.Workspace.IsOpen);
            Assert.Empty(_h.State.Jobs);
            Assert.Equal(0, _h.Http.Sends);
            Assert.Empty(_h.Js.UnexpectedCalls);
        }
        finally
        {
            foreach (var registration in registrations)
            {
                registration.Dispose();
            }
            hold.Release();
            await SettleQuietlyAsync(close);
        }
    }

    // ------------------------------------------------------------------------------------
    // 2. Revise must not start at the close boundary.
    // ------------------------------------------------------------------------------------

    /// <summary>PREDICTED GREEN (a control, and the baseline the two reds below depend on). With
    /// the workspace open and no close, the same marked Ready job and fixture key DO claim the job
    /// and start <c>annotatePng</c>. The red tests therefore fail on the boundary, not on a
    /// missing precondition. The annotation is cancelled, never completed, so no countdown and
    /// no provider call can follow.</summary>
    [Fact]
    public async Task Control_Revise_OnOpenWorkspace_ClaimsAndStartsAnnotation()
    {
        var group = await OpenAAsync(withFixtureKey: true);
        var job = MarkedReadyJob(group, sheetFile: null);
        _h.State.Jobs.Add(job);
        var originalCts = job.Cts;

        Task? revise = null;
        int annotations;
        JobState stateAfterCall;
        bool freshClaim;
        AnnotationRequest? request = null;
        try
        {
            revise = _h.Track(_h.State.ReviseJobAsync(job));
            annotations = _h.Js.AnnotationCount;
            stateAfterCall = job.State;
            freshClaim = !ReferenceEquals(originalCts, job.Cts);
            if (annotations == 1)
            {
                request = _h.Js.Annotation(0);
            }
        }
        finally
        {
            _h.Js.CancelAllPendingAnnotations();
            await SettleQuietlyAsync(revise);
        }

        Assert.Equal(1, annotations);
        Assert.Equal(JobState.Queued, stateAfterCall);
        Assert.True(freshClaim);
        Assert.NotNull(request);
        Assert.Equal(1, request.RegionCount);
        Assert.True(SameBytes(RevisionSeed.OriginalBytes(), request.SourcePng));
        Assert.True(revise!.IsCompletedSuccessfully);
        Assert.Equal(JobState.Ready, job.State); // the revision's finally
        Assert.Equal(0, job.Countdown);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);
    }

    /// <summary>PREDICTED RED. Close is parked in its final <c>project.json</c> write
    /// (<c>_closingWorkspace</c> set, workspace still open, the job still listed and Ready). A
    /// public <c>ReviseJobAsync</c> on that job must refuse: no fresh claim, no state change, no
    /// countdown, no <c>annotatePng</c>, zero HTTP.
    ///
    /// Current source: <c>_closingWorkspace</c> only gates <c>ScheduleAutoSave</c>, so Revise
    /// claims (new Cts, Queued) and calls <c>annotatePng</c> synchronously. The annotation is
    /// cancelled in <c>finally</c>, so the 5 s countdown is never reached.</summary>
    [Fact]
    public async Task Revise_WhileCloseFinalWriteHeld_RefusesWithoutClaimOrAnnotation()
    {
        var group = await OpenAAsync(withFixtureKey: true);
        var job = MarkedReadyJob(group, sheetFile: null);
        _h.State.Jobs.Add(job);

        var hold = _h.Store.HoldNextWrite(ProjectFile);
        var close = _h.Track(_h.State.CloseWorkspaceAsync());
        Task? revise = null;
        ReviseObservation observed;
        try
        {
            await hold.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.False(close.IsCompleted, "Close should be parked in its final project.json write.");
            Assert.True(_h.Workspace.IsOpen);
            Assert.Contains(job, _h.State.Jobs);
            Assert.Equal(JobState.Ready, job.State); // CancelActiveWork leaves Ready jobs alone

            var originalCts = job.Cts;
            var credential = _h.State.HasProviderCredential;
            revise = _h.Track(_h.State.ReviseJobAsync(job));
            observed = new ReviseObservation(
                _h.Js.AnnotationCount, job.State, !ReferenceEquals(originalCts, job.Cts), job.Countdown, credential);
        }
        finally
        {
            _h.Js.CancelAllPendingAnnotations(); // before the release: no countdown, ever
            await SettleQuietlyAsync(revise);
            hold.Release();
            await SettleQuietlyAsync(close);
        }

        Assert.True(close.IsCompletedSuccessfully);
        Assert.False(_h.Workspace.IsOpen);
        Assert.Empty(_h.Js.UnexpectedCalls);
        var findings = ReviseFindings(observed);
        // PREDICTED RED: "1 annotatePng call(s) started", "claimed", "moved to Queued".
        Assert.True(findings.Count == 0, Report(
            $"ReviseJobAsync was not refused while CloseWorkspaceAsync held its final write " +
            $"(credential present at call: {observed.Credential}):", findings));
    }

    /// <summary>PREDICTED RED. After a completed close, a STALE reference to the old session's
    /// Ready job (no longer in <c>Jobs</c>, its pixels and marks still on the object) must be
    /// refused just the same.
    ///
    /// Current source: nothing checks membership or the session, and <c>ResetSessionState</c>
    /// does not clear the in-memory key, so Revise claims and starts <c>annotatePng</c>. If a
    /// future fix also clears the key on close, this still passes by refusal. The message
    /// reports whether the credential was present, so the reason is visible.</summary>
    [Fact]
    public async Task Revise_StaleReadyJobAfterClose_RefusesWithoutClaimOrAnnotation()
    {
        var group = await OpenAAsync(withFixtureKey: true);
        var job = MarkedReadyJob(group, sheetFile: null);
        _h.State.Jobs.Add(job);

        await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
        Assert.False(_h.Workspace.IsOpen);
        Assert.DoesNotContain(job, _h.State.Jobs);
        Assert.Equal(JobState.Ready, job.State);
        Assert.NotNull(job.RawPng);
        Assert.NotEmpty(job.Blocks);

        var originalCts = job.Cts;
        var credential = _h.State.HasProviderCredential;
        Task? revise = null;
        ReviseObservation observed;
        try
        {
            revise = _h.Track(_h.State.ReviseJobAsync(job));
            observed = new ReviseObservation(
                _h.Js.AnnotationCount, job.State, !ReferenceEquals(originalCts, job.Cts), job.Countdown, credential);
        }
        finally
        {
            _h.Js.CancelAllPendingAnnotations();
            await SettleQuietlyAsync(revise);
        }

        Assert.Empty(_h.Js.UnexpectedCalls);
        var findings = ReviseFindings(observed);
        // PREDICTED RED: "1 annotatePng call(s) started", "claimed", "moved to Queued".
        Assert.True(findings.Count == 0, Report(
            $"ReviseJobAsync ran on a job the closed session no longer lists " +
            $"(credential present at call: {observed.Credential}):", findings));
    }

    // ------------------------------------------------------------------------------------
    // 3. An import whose archive write straddles the close must not resurrect.
    // ------------------------------------------------------------------------------------

    /// <summary>PREDICTED GREEN (a control). Without a close, the same import with the same
    /// FAKE bytes archives under <c>generations/*-import.png</c>, measures 2x1 through the
    /// scripted <c>imageSize</c>, gets the deterministic fake preview, and is published. If
    /// the red test below ever passes because the import threw on an unscripted call, this
    /// control and that test's no-unexpected-calls assertion will show it.</summary>
    [Fact]
    public async Task Control_CreateImportJob_OnOpenWorkspace_PublishesReadyJobWithFakeSize()
    {
        var group = await OpenAAsync(withFixtureKey: false);
        group.LastExport = Manifest();
        var raw = ImportSheet();

        await _h.Track(_h.State.CreateImportJobAsync(raw)).WaitAsync(WorkspaceBounds.Signal);

        var job = Assert.Single(_h.State.Jobs);
        Assert.Equal("import", job.Kind);
        Assert.Same(group, job.Group);
        Assert.Equal(JobState.Ready, job.State);
        Assert.Equal(2, job.SheetWidth);
        Assert.Equal(1, job.SheetHeight);
        Assert.Equal(RevisionFakeImage.Preview(raw), job.PreviewUrl);
        Assert.NotNull(job.SheetFile);
        Assert.True(IsImportArchive(job.SheetFile), job.SheetFile);
        Assert.True(SameBytes(raw, _h.Store.ReadFile(FolderA, job.SheetFile)));
        Assert.Equal(1, _h.Js.Count(CloseBoundaryJsRuntime.ImageSize));
        Assert.Equal(1, _h.Js.Count(CloseBoundaryJsRuntime.PreviewDataUrl));
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);
    }

    /// <summary>PREDICTED RED. <c>CreateImportJobAsync</c> is parked in its archive write. The
    /// workspace then closes completely, and the write is released. The old session's import
    /// must not be published into the new session's <c>Jobs</c> (or tabs).
    ///
    /// Current source: after the released write, the import builds the job against the OLD
    /// group, measures it (the scripted fake <c>imageSize</c>/preview answer, so it does NOT
    /// throw), and does <c>Jobs.Insert(0, job)</c> into the reset session. "Claims success" is
    /// not separately observable: its "Received ..." status is not an error, so it never reaches
    /// the public <c>Banner</c>.</summary>
    [Fact]
    public async Task CreateImportJob_ArchiveWriteStraddlesClose_DoesNotPublishIntoNewSession()
    {
        var group = await OpenAAsync(withFixtureKey: false);
        group.LastExport = Manifest();
        var raw = ImportSheet();

        var pattern = _h.Js.HoldNextWriteWhere("generations/*-import.png", IsImportArchive);
        var import = _h.Track(_h.State.CreateImportJobAsync(raw));
        WorkspaceWriteHold? hold = null;
        Exception? importFault = null;
        int sizeCallsAtRelease;
        try
        {
            hold = await pattern.Armed.WaitAsync(WorkspaceBounds.Signal);
            var archived = await hold.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.Equal(FolderA, archived.Folder);
            Assert.True(IsImportArchive(archived.Path), archived.Path);
            Assert.False(import.IsCompleted, "the import should be parked in its archive write");
            Assert.Empty(_h.State.Jobs);

            await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
            Assert.False(_h.Workspace.IsOpen);
            Assert.Empty(_h.State.Jobs);
            Assert.Null(_h.State.ActiveGroup);
            Assert.False(import.IsCompleted);

            sizeCallsAtRelease = _h.Js.Count(CloseBoundaryJsRuntime.ImageSize);
            hold.Release();
            try
            {
                await import.WaitAsync(WorkspaceBounds.Settle);
            }
            catch (OperationCanceledException)
            {
                // An acceptable refusal.
            }
            catch (Exception ex) when (ex is not TimeoutException)
            {
                importFault = ex;
            }
        }
        finally
        {
            hold?.Release();
            _h.Js.ReleaseAllHolds();
            await SettleQuietlyAsync(import);
        }

        // Not a false green: a refused (unscripted) interop call would show here first.
        Assert.Empty(_h.Js.UnexpectedCalls);
        Assert.Equal(0, _h.Http.Sends);

        var findings = new List<string>();
        if (importFault is not null)
        {
            findings.Add($"CreateImportJobAsync faulted after the release: {importFault.GetType().Name}: {importFault.Message}");
        }
        foreach (var resurrected in _h.State.Jobs.Where(j => j.Kind == "import"))
        {
            findings.Add(
                $"the old session's import job was published into the new session's Jobs: group " +
                $"'{resurrected.Group.Name}', SheetFile '{resurrected.SheetFile}', " +
                $"{resurrected.SheetWidth}x{resurrected.SheetHeight} " +
                $"(imageSize calls after release: {_h.Js.Count(CloseBoundaryJsRuntime.ImageSize) - sizeCallsAtRelease})");
        }
        if (_h.State.OpenTabs.Count != 0 || _h.State.ActiveJob is not null)
        {
            findings.Add($"tabs/active job changed in the new session ({_h.State.OpenTabs.Count} tab(s))");
        }
        // PREDICTED RED: one "published into the new session's Jobs ... 2x1 (imageSize calls after release: 1)".
        Assert.True(findings.Count == 0,
            Report("An import that straddled CloseWorkspaceAsync resurfaced afterwards:", findings));
    }

    // ------------------------------------------------------------------------------------
    // 4. An apply whose first redraw write straddles the close must not touch the blank project.
    // ------------------------------------------------------------------------------------

    /// <summary>PREDICTED RED. <c>ApplySliceAsync</c> runs on a Placing job with two tiny
    /// NON-sprite placements (<c>w1</c>, <c>w2</c>, 1x1 each, so no keying, trimming or footprint
    /// maths). It is parked in the first <c>redraws/</c> write. The workspace closes completely,
    /// and the write is released. The blank post-close project must gain no
    /// <c>TileVersions</c> or <c>Meta</c>, and the reset redraw cache must not gain the second
    /// tile.
    ///
    /// Current source: after the release, the loop carries on. <c>w1</c>'s version (and meta)
    /// are added to the NEW <c>Project</c>. Then <c>w2</c> runs <c>SetRedraw</c> into the
    /// cleared cache and gets a version too (its writes are skipped only because
    /// <c>IsOpen</c> is false). The revision-copy write for <c>w1</c> also lands in folder A
    /// after the close (JS root is not cleared). That is reported nowhere here because its path is
    /// timestamped.</summary>
    [Fact]
    public async Task ApplySlice_FirstRedrawWriteStraddlesClose_DoesNotWriteIntoBlankProject()
    {
        var group = await OpenAAsync(withFixtureKey: false);
        var job = Job(group, JobState.Placing, "close-boundary-apply");
        job.Placements = [WallPlacement(WallOne, 40), WallPlacement(WallTwo, 80)];
        _h.State.Jobs.Add(job);

        var firstRedraw = "redraws/" + _h.State.FileNameFor(WallOne);
        var hold = _h.Store.HoldNextWrite(firstRedraw);
        var apply = _h.Track(_h.State.ApplySliceAsync(job));
        Exception? applyFault = null;
        try
        {
            var held = await hold.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.Equal(FolderA, held.Folder);
            Assert.True(_h.State.HasRedraw(WallOne), "w1's redraw is set before its write");
            Assert.False(_h.State.HasRedraw(WallTwo));
            Assert.False(apply.IsCompleted);

            await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
            Assert.False(_h.Workspace.IsOpen);
            Assert.Empty(_h.State.Project.TileVersions); // blank project
            Assert.False(_h.State.HasRedraw(WallOne));   // ResetSessionState cleared it
            Assert.False(apply.IsCompleted);

            hold.Release();
            try
            {
                await apply.WaitAsync(WorkspaceBounds.Settle);
            }
            catch (OperationCanceledException)
            {
                // An acceptable refusal.
            }
            catch (Exception ex) when (ex is not TimeoutException)
            {
                applyFault = ex;
            }
        }
        finally
        {
            hold.Release();
            await SettleQuietlyAsync(apply);
        }

        Assert.Empty(_h.Js.UnexpectedCalls);
        Assert.Equal(0, _h.Http.Sends);

        var findings = new List<string>();
        if (applyFault is not null)
        {
            findings.Add($"ApplySliceAsync faulted after the release: {applyFault.GetType().Name}: {applyFault.Message}");
        }
        var versioned = _h.State.Project.TileVersions.Keys.Order(StringComparer.Ordinal).ToList();
        if (versioned.Count > 0)
        {
            findings.Add($"the blank post-close Project gained TileVersions for [{string.Join(", ", versioned)}]");
        }
        var meta = new[] { WallOne, WallTwo }.Where(_h.State.Project.Meta.ContainsKey).ToList();
        if (meta.Count > 0)
        {
            findings.Add($"the blank post-close Project gained Meta for [{string.Join(", ", meta)}]");
        }
        var redraws = new[] { WallOne, WallTwo }.Where(_h.State.HasRedraw).ToList();
        if (redraws.Count > 0)
        {
            findings.Add($"the reset redraw cache gained old-session redraw(s) [{string.Join(", ", redraws)}]");
        }
        // PREDICTED RED: TileVersions [w1, w2]; Meta [w1, w2]; redraw [w2].
        Assert.True(findings.Count == 0,
            Report("An apply that straddled CloseWorkspaceAsync wrote into the next session:", findings));
    }

    // ------------------------------------------------------------------------------------
    // 5. Closing mid-revision keeps the original sheet reviewable.
    // ------------------------------------------------------------------------------------

    /// <summary>PREDICTED RED. This is a USABILITY CONTRACT, stated narrowly. A Ready job whose
    /// archived sheet (<c>SheetFile</c>) is valid and on disk starts a revision. The workspace
    /// closes while that revision is still parked in <c>annotatePng</c>. Nothing about the
    /// original changed (the revision commits only at its end), so the job should come back
    /// REVIEWABLE: persisted and restored as Ready with the same SheetFile, and its sheet
    /// should reload through the public <c>SelectJobAsync</c>.
    ///
    /// This does NOT ask that "Queued/Running + SheetFile" map to Ready in general. A fresh
    /// generation that is Running has no reviewable result, and its Interrupted restore is
    /// correct. The contract covers only a revision on top of an already-reviewable sheet.
    ///
    /// The reopen is a SECOND StudioState and harness (no shared memory). Its fake folder is
    /// seeded with exactly the bytes the first session left in folder A for
    /// <c>project.json</c> and the original sheet.
    ///
    /// Current source: the revision's claim set the job to Queued, the close's final flush
    /// records <c>"Queued"</c>, and <c>RestoreJobHistory</c> maps Queued to Interrupted, so the
    /// original is no longer reviewable.</summary>
    [Fact]
    public async Task Close_WhileRevisionAnnotationHeld_PersistsReviewableOriginalAsReady()
    {
        var group = await OpenAAsync(withFixtureKey: true,
            new Dictionary<string, byte[]> { [OriginalSheet] = RevisionSeed.OriginalBytes() });
        var job = MarkedReadyJob(group, OriginalSheet);
        _h.State.Jobs.Add(job);

        var revise = _h.Track(_h.State.ReviseJobAsync(job));
        byte[] flushedBytes;
        try
        {
            Assert.Equal(1, _h.Js.AnnotationCount); // precondition: parked in annotatePng
            Assert.False(revise.IsCompleted);

            var finalWrite = _h.Store.NextWriteStarted(ProjectFile);
            await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
            flushedBytes = (await finalWrite.WaitAsync(WorkspaceBounds.Signal)).Bytes;
            Assert.False(_h.Workspace.IsOpen);
            Assert.False(revise.IsCompleted, "the revision should still be parked across the close");
        }
        finally
        {
            _h.Js.CancelAllPendingAnnotations();
            await SettleQuietlyAsync(revise);
        }
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);

        var findings = new List<string>();
        var record = JsonSerializer.Deserialize<Project>(flushedBytes)!.JobHistory
            .SingleOrDefault(r => r.Id == job.Id);
        if (record is null)
        {
            findings.Add("the close's final flush did not record the job at all");
        }
        else
        {
            if (record.State != nameof(JobState.Ready))
            {
                findings.Add($"the close's final flush persisted the job as \"{record.State}\", not \"Ready\"");
            }
            if (record.SheetFile != OriginalSheet)
            {
                findings.Add($"the persisted SheetFile is '{record.SheetFile}', not the original '{OriginalSheet}'");
            }
        }

        var persisted = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [ProjectFile] = _h.Store.ReadFile(FolderA, ProjectFile)!,
            [OriginalSheet] = _h.Store.ReadFile(FolderA, OriginalSheet)!,
        };
        Assert.True(SameBytes(flushedBytes, persisted[ProjectFile]), "nothing may write project.json after the close");

        await using (var reopened = new CloseBoundaryHarness())
        {
            reopened.Store.AddFolder(FolderA, persisted);
            await reopened.OpenByPickAsync(FolderA);
            var restored = reopened.State.Jobs.SingleOrDefault(j => j.Id == job.Id);
            if (restored is null)
            {
                findings.Add("the reopened session does not list the job");
            }
            else if (restored.State != JobState.Ready)
            {
                findings.Add($"the reopened session restored the job as {restored.State}, so its original sheet is not reviewable");
            }
            else
            {
                await reopened.Track(reopened.State.SelectJobAsync(restored)).WaitAsync(WorkspaceBounds.Signal);
                if (!SameBytes(RevisionSeed.OriginalBytes(), restored.RawPng) ||
                    restored.SheetWidth != RevisionSeed.Width || restored.SheetHeight != RevisionSeed.Height)
                {
                    findings.Add(
                        $"the reopened Ready job did not reload its original: " +
                        $"{RevisionFakeImage.Describe(restored.RawPng)}, {restored.SheetWidth}x{restored.SheetHeight}");
                }
            }
            Assert.Equal(0, reopened.Http.Sends);
            Assert.Empty(reopened.Js.UnexpectedCalls);
        }

        // PREDICTED RED: persisted as "Queued", and the reopened session restored it as Interrupted.
        Assert.True(findings.Count == 0, Report(
            "Closing mid-revision lost the reviewable original (usability contract, see summary):", findings));
    }
}
