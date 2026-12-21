using System.Diagnostics;
using AppWorkflowTests.Fakes;
using TextureStudio.App.Services;
using TextureStudio.Core.Model;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace AppWorkflowTests;

/// <summary>Workspace persistence regressions on the REAL StudioState + WorkspaceService,
/// driven only through public members (<c>OpenWorkspaceAsync</c>,
/// <c>OpenRecentWorkspaceAsync</c>, <c>Notify</c>, <c>FlushAsync</c>,
/// <c>CloseWorkspaceAsync</c>, <c>Project</c>, <c>Jobs</c>, <c>ActiveGroup</c>). There is no
/// reflection and no copied production code. See WorkspacePersistenceTests.README.md for the
/// source facts, predictions and limits.
///
/// Expected on current source: 4 RED (defects 1, 2, and 3 via picker and via recent),
/// 3 GREEN (fake-model control, clean-close control, switch-to-populated-folder control).
/// The reds are NOT fixed here. Production changes belong to another worker.</summary>
public sealed class WorkspacePersistenceTests : IAsyncLifetime
{
    private readonly WorkspaceHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    private static WorkspaceProjectFacts Facts(byte[]? bytes) => WorkspaceProjectFacts.Of(bytes);

    private static string Report(string headline, List<string> findings) =>
        headline + Environment.NewLine + string.Join(Environment.NewLine, findings.Select(f => " - " + f));

    // ------------------------------------------------------------------------------------
    // Fake-model control
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN. Pins the fake to interop.js's root model, using the real
    /// WorkspaceService:
    /// <list type="bullet">
    /// <item>C# <c>Close()</c> forgets the name, but JS root stays put, so a later
    /// <c>wsWrite</c> still lands in the folder.</item>
    /// <item>A key file reads as fake empty and is recorded.</item>
    /// <item>Unknown identifiers, and a picker with no scripted answer, throw and are
    /// recorded.</item>
    /// </list>
    /// This uses its own runtime, so the harness's invariants stay clean.</summary>
    [Fact]
    public async Task Control_WorkspaceFake_MirrorsInteropRootModel_AndRefusesUnknownCalls()
    {
        var js = new WorkspaceJsRuntime();
        js.AddFolder(FolderA);
        js.QueuePick(FolderA);
        var ws = new WorkspaceService(js);

        Assert.True(await ws.PickAsync().WaitAsync(WorkspaceBounds.Signal));
        Assert.Equal(FolderA, ws.Name);
        Assert.Equal(FolderA, js.RootName);

        ws.Close();
        Assert.False(ws.IsOpen);
        Assert.Equal(FolderA, js.RootName); // WorkspaceService.cs:92-96 never reaches JS

        await ws.WriteAsync("after-close.bin", [7]).WaitAsync(WorkspaceBounds.Signal);
        Assert.True(SameBytes([7], js.ReadFile(FolderA, "after-close.bin")),
            "A write after C# Close() must still land in the JS root folder.");

        Assert.Null(await ws.ReadAsync(StudioState.ApiKeyFileName).WaitAsync(WorkspaceBounds.Signal));
        Assert.Equal(StudioState.ApiKeyFileName, Assert.Single(js.KeyFileReads));

        await Assert.ThrowsAsync<UnexpectedWorkspaceJsCallException>(() => ws.HasStoredHandleAsync());
        await Assert.ThrowsAsync<UnexpectedWorkspaceJsCallException>(() => ws.PickAsync());
        Assert.Equal(2, js.UnexpectedCalls.Count);
        Assert.Equal(0, js.OutstandingWrites);
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);
    }

    // ------------------------------------------------------------------------------------
    // Defect 1: a Notify during CloseWorkspaceAsync's final flush leaves a debounced save
    // that writes an EMPTY project into the closed folder ~1.5 s later.
    // ------------------------------------------------------------------------------------

    private sealed record CloseObservation(
        WorkspaceWriteRecord FinalFlush,
        bool OpenAfterClose,
        int GroupsAfterClose,
        byte[]? StoredAtClose,
        WorkspaceWriteRecord? LaterWrite,
        TimeSpan LaterWriteAt,
        byte[]? StoredAfterWindow);

    /// <summary>Shared by the red test and its control. They differ ONLY in the one public
    /// <c>Notify()</c> made while the final flush's write is parked.</summary>
    private async Task<CloseObservation> CloseWithFinalFlushHeldAsync(bool notifyWhileHeld)
    {
        _h.Js.AddFolder(FolderA, ProjectFolderA());
        await _h.OpenByPickAsync(FolderA);
        await _h.SettleAutosaveAsync();
        var opened = Facts(_h.Js.ReadFile(FolderA, ProjectFile));
        Assert.Contains(GroupA, opened.Groups);
        Assert.Contains(ItemA, opened.Items);

        var hold = _h.Js.HoldNextWrite(ProjectFile);
        var close = _h.Track(_h.State.CloseWorkspaceAsync());
        var finalFlush = await hold.Started.WaitAsync(WorkspaceBounds.Signal);
        Assert.False(close.IsCompleted, "CloseWorkspaceAsync should be parked in its flush's wsWrite.");
        Assert.True(_h.Workspace.IsOpen);

        var later = _h.Js.NextWriteStarted(ProjectFile);
        var window = Stopwatch.StartNew();
        if (notifyWhileHeld)
        {
            _h.State.Notify(); // public; IsOpen is still true, so ScheduleAutoSave arms a debounce
        }
        hold.Release();
        await close.WaitAsync(WorkspaceBounds.Settle);
        var openAfterClose = _h.Workspace.IsOpen;
        var groupsAfterClose = _h.State.Project.Groups.Count;
        var storedAtClose = _h.Js.ReadFile(FolderA, ProjectFile);

        var laterWrite = await WorkspaceBounds.SignalOrNullAsync(
            later, WorkspaceBounds.DebounceObservation - window.Elapsed);
        return new CloseObservation(
            finalFlush, openAfterClose, groupsAfterClose, storedAtClose,
            laterWrite, window.Elapsed, _h.Js.ReadFile(FolderA, ProjectFile));
    }

    private void AssertCloseCommonFacts(CloseObservation o)
    {
        var flushed = Facts(o.FinalFlush.Bytes);
        Assert.Equal(FolderA, o.FinalFlush.Folder);
        Assert.Contains(GroupA, flushed.Groups);
        Assert.Contains(ItemA, flushed.Items);
        Assert.Contains(TileA, flushed.GroupTileKeys);
        Assert.False(o.OpenAfterClose);
        Assert.Equal(0, o.GroupsAfterClose); // ResetSessionState: Project = new Project()
        Assert.True(SameBytes(o.FinalFlush.Bytes, o.StoredAtClose),
            "At the moment CloseWorkspaceAsync returned, A's project.json should be the final flush's bytes.");
        Assert.Equal(FolderA, _h.Js.RootName); // interop.js keeps root after a C# close
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);
    }

    /// <summary>GREEN control. Same steps as the red test without the Notify: the final flush
    /// is held, released, and the close completes. For the whole 3 s window from the release
    /// nothing else writes, and A's project.json stays byte-for-byte what the final flush wrote,
    /// meaning group, item and tile intact.</summary>
    [Fact]
    public async Task Control_CloseWorkspaceAsync_CleanClose_LeavesFinalFlushInPlace()
    {
        var o = await CloseWithFinalFlushHeldAsync(notifyWhileHeld: false);
        AssertCloseCommonFacts(o);
        Assert.Null(o.LaterWrite);
        Assert.True(SameBytes(o.FinalFlush.Bytes, o.StoredAfterWindow),
            $"A's project.json changed after a clean close: {Facts(o.StoredAfterWindow)}");
    }

    /// <summary>RED on current source.
    /// <list type="number">
    /// <item><c>CloseWorkspaceAsync</c> → <c>FlushAsync</c> is parked in its <c>wsWrite</c>.</item>
    /// <item>The public <c>Notify()</c> runs (as any OnChange-raising edit would).</item>
    /// <item>The workspace is still open, so <c>ScheduleAutoSave</c> arms a new 1.5 s
    /// debounce.</item>
    /// <item>The flush is released, and Close's <c>ResetSessionState</c> sets
    /// <c>Project = new Project()</c>.</item>
    /// <item>The post-close <c>Notify</c> from <c>SetStatus</c> returns early on <c>!IsOpen</c>
    /// and does NOT cancel that debounce.</item>
    /// <item><c>SaveProjectToWorkspaceAsync</c> has no IsOpen guard, and JS root still points at
    /// A, so the debounced save writes the empty project over A's project.json.</item>
    /// </list>
    /// The test waits &gt; 1.5 s (bounded at 3 s from the Notify).</summary>
    [Fact]
    public async Task CloseWorkspaceAsync_NotifyDuringFinalFlush_PendingAutosaveDoesNotOverwriteClosedWorkspace()
    {
        var o = await CloseWithFinalFlushHeldAsync(notifyWhileHeld: true);
        AssertCloseCommonFacts(o);

        var findings = new List<string>();
        if (o.LaterWrite is { } stray)
        {
            findings.Add(
                $"a project.json write (#{stray.Sequence}) started {o.LaterWriteAt.TotalMilliseconds:F0} ms " +
                $"after the Notify, i.e. after CloseWorkspaceAsync had returned, into '{stray.Folder}': " +
                $"{Facts(stray.Bytes)}");
        }
        if (!SameBytes(o.FinalFlush.Bytes, o.StoredAfterWindow))
        {
            findings.Add(
                $"'{FolderA}/{ProjectFile}' no longer holds the final flush. " +
                $"Expected {Facts(o.FinalFlush.Bytes)}; found {Facts(o.StoredAfterWindow)}");
        }
        // PREDICTED RED: both findings, the stray write ~1500 ms after the Notify carrying
        // "groups []; items []", and A's file replaced by that empty project.
        Assert.True(findings.Count == 0,
            Report("A debounced save outlived CloseWorkspaceAsync:", findings));
    }

    // ------------------------------------------------------------------------------------
    // Defect 2: FlushAsync awaits only the NEWEST _autoSaveTask, so an earlier auto-save that
    // is already mid-write is left running and overlaps the flush's own write.
    // ------------------------------------------------------------------------------------

    /// <summary>RED on current source.
    /// <list type="number">
    /// <item><c>Notify()</c> arms T1. After the 1.5 s debounce, T1 is parked in its
    /// <c>wsWrite</c>. That is the only debounce wait here, and it is signal-bounded.</item>
    /// <item>An edit plus <c>Notify()</c> cancels T1's token, which no longer matters because T1
    /// is past its delay, and REPLACES <c>_autoSaveTask</c> with T2.</item>
    /// <item><c>FlushAsync</c> cancels and awaits T2 only (its single <c>_autoSaveTask</c>),
    /// then issues its own write while T1's is still outstanding, and returns.</item>
    /// </list>
    /// Proven: overlapping writers and an unawaited earlier task. NOT asserted: which bytes a
    /// real browser keeps when two <c>createWritable</c> streams to one file close out of
    /// order. The newest-snapshot check is made only on the write that started LAST, and on the
    /// store only when no writes overlapped.</summary>
    [Fact]
    public async Task FlushAsync_WhileEarlierAutosaveIsMidWrite_AwaitsItAndNewestSnapshotIsLast()
    {
        _h.Js.AddFolder(FolderA, ProjectFolderA());
        await _h.OpenByPickAsync(FolderA);
        await _h.SettleAutosaveAsync();

        var hold1 = _h.Js.HoldNextWrite(ProjectFile);
        _h.State.Notify(); // arms T1
        var t1 = await hold1.Started.WaitAsync(WorkspaceBounds.Signal); // ~1.5 s debounce
        Assert.DoesNotContain(NewestEditA, Facts(t1.Bytes).Items);
        Assert.Contains(GroupA, Facts(t1.Bytes).Groups);

        _h.State.Project.Items.Add(new TileItem { Id = NewestEditA, Name = NewestEditA });
        _h.State.Notify(); // arms T2, which replaces _autoSaveTask while T1 is mid-write

        var nextWrite = _h.Js.NextWriteStarted(ProjectFile);
        var flush = _h.Track(_h.State.FlushAsync());

        var flushProgressedWhileT1Held = false;
        try
        {
            await Task.WhenAny(flush, nextWrite).WaitAsync(WorkspaceBounds.QuietWindow);
            flushProgressedWhileT1Held = true;
        }
        catch (TimeoutException)
        {
            // The passing path: FlushAsync is waiting for T1.
        }
        var flushReturnedWhileT1Held = false;
        if (flushProgressedWhileT1Held)
        {
            try
            {
                await flush.WaitAsync(WorkspaceBounds.Settle);
            }
            catch (TimeoutException)
            {
                // It wrote but still waits for T1. That is acceptable for this facet.
            }
            flushReturnedWhileT1Held = flush.IsCompleted && !hold1.IsReleased && !t1.Completed;
        }

        hold1.Release();
        await flush.WaitAsync(WorkspaceBounds.Settle);
        await _h.Js.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);

        var all = _h.Js.Writes(ProjectFile);
        var afterT1 = all.Where(w => w.Sequence > t1.Sequence).ToList();
        var overlapping = all.Where(w => w.OutstandingAtStart > 0).ToList();
        var stored = _h.Js.ReadFile(FolderA, ProjectFile);

        var findings = new List<string>();
        if (flushReturnedWhileT1Held)
        {
            findings.Add(
                $"FlushAsync returned while auto-save T1's write (#{t1.Sequence}) was still in flight. " +
                "It awaited only the newest _autoSaveTask (T2), never T1.");
        }
        foreach (var w in overlapping)
        {
            findings.Add(
                $"write #{w.Sequence} to '{w.Folder}/{w.Path}' started while {w.OutstandingAtStart} " +
                "earlier write(s) to the same file were still in flight (overlapping writers).");
        }
        if (afterT1.LastOrDefault() is not { } last)
        {
            findings.Add("no project.json write followed T1, so the newest edit was never written.");
        }
        else if (!Facts(last.Bytes).Items.Contains(NewestEditA))
        {
            findings.Add($"the last-started write (#{last.Sequence}) lacks the newest edit: {Facts(last.Bytes)}");
        }
        if (overlapping.Count == 0 && !Facts(stored).Items.Contains(NewestEditA))
        {
            findings.Add($"with no overlap, A's project.json still lacks the newest edit: {Facts(stored)}");
        }
        // PREDICTED RED: "FlushAsync returned while ... T1 ..." and "write #N ... started while 1
        // earlier write(s) ...". The last-started write DOES carry the newest edit today.
        Assert.True(findings.Count == 0, Report(
            "FlushAsync did not serialise behind the earlier auto-save. (For information only, " +
            "under the fake's commit-on-completion model, which is not a browser claim: " +
            $"'{FolderA}/{ProjectFile}' ends as {Facts(stored)}.)", findings));
    }

    // ------------------------------------------------------------------------------------
    // Defect 3: switching A -> empty B without a close. LoadFromWorkspaceCoreAsync replaces
    // Project/Jobs only inside `if (projectJson is not null)`, and nothing persists A's
    // pending edit to A before root moves.
    // ------------------------------------------------------------------------------------

    private async Task SwitchAsync(string route, string folder)
    {
        switch (route)
        {
            case "picker":
                _h.Js.QueuePick(folder);
                await _h.Track(_h.State.OpenWorkspaceAsync()).WaitAsync(WorkspaceBounds.Signal);
                break;
            case "recent":
                var id = "recent-" + folder;
                _h.Js.RememberRecent(id, folder);
                // What the wizard does first. It also caches the handle, as in interop.js:379-380.
                var listed = await _h.Workspace.RecentsAsync().WaitAsync(WorkspaceBounds.Signal);
                Assert.Contains(listed, r => r.Id == id);
                var opened = _h.State.OpenRecentWorkspaceAsync(id);
                _h.Track(opened);
                Assert.True(await opened.WaitAsync(WorkspaceBounds.Signal),
                    $"OpenRecentWorkspaceAsync('{id}') returned false.");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(route), route, "picker | recent");
        }
        Assert.Equal(folder, _h.Workspace.Name);
        Assert.Equal(folder, _h.Js.RootName);
        Assert.Empty(_h.Js.UnexpectedCalls);
    }

    /// <summary>Open A, settle, then add a live job and an item, and <c>Notify()</c> so the edit
    /// is PENDING in the debounce, not yet on disk.</summary>
    private async Task OpenAWithPendingEditAsync()
    {
        _h.Js.AddFolder(FolderA, ProjectFolderA());
        await _h.OpenByPickAsync(FolderA);
        await _h.SettleAutosaveAsync();
        Assert.Contains(GroupA, Facts(_h.Js.ReadFile(FolderA, ProjectFile)).Groups);

        var groupA = _h.State.Project.Groups.Single(g => g.Name == GroupA);
        _h.State.Jobs.Add(ReadyJob(groupA, JobLabelA));
        _h.State.Project.Items.Add(new TileItem { Id = PendingEditA, Name = PendingEditA });
        _h.State.Notify();
        Assert.DoesNotContain(PendingEditA, Facts(_h.Js.ReadFile(FolderA, ProjectFile)).Items);
    }

    /// <summary>The safe switch contract closes A on the previous UI action, then opens B
    /// from a fresh picker/recent click. All original isolation and pending-edit assertions
    /// remain. WorkspaceOpenGuardTests separately proves direct reopening is refused before
    /// any picker/permission call, preserving browser user activation for allowed opens.</summary>
    [Theory]
    [InlineData("picker")]
    [InlineData("recent")]
    public async Task CloseThenSwitchToEmptyFolder_NeitherCarriesAIntoBNorLosesPendingAEdit(string route)
    {
        _h.Js.AddFolder(FolderB); // empty: no project.json
        await OpenAWithPendingEditAsync();
        await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
        Assert.False(_h.Workspace.IsOpen);

        await SwitchAsync(route, FolderB);

        var memoryGroups = _h.State.Project.Groups.Select(g => g.Name).ToList();
        var memoryItems = _h.State.Project.Items.Select(i => i.Name).ToList();
        var memoryJobs = _h.State.Jobs.Select(j => j.VariantLabel).ToList();
        var activeGroup = _h.State.ActiveGroup?.Name;

        await _h.SettleAutosaveAsync();
        var a = Facts(_h.Js.ReadFile(FolderA, ProjectFile));
        var b = Facts(_h.Js.ReadFile(FolderB, ProjectFile));
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);

        var findings = new List<string>();
        if (memoryGroups.Contains(GroupA) || memoryItems.Contains(ItemA) || memoryItems.Contains(PendingEditA))
        {
            findings.Add($"in memory after opening '{FolderB}', the project is still A's: " +
                         $"groups [{string.Join(", ", memoryGroups)}], items [{string.Join(", ", memoryItems)}]");
        }
        if (activeGroup == GroupA)
        {
            findings.Add($"ActiveGroup is still A's '{GroupA}'");
        }
        if (memoryJobs.Contains(JobLabelA))
        {
            findings.Add($"A's job '{JobLabelA}' is still in the jobs rail");
        }
        if (b.Mentions(GroupA) || b.Mentions(ItemA) || b.Mentions(PendingEditA) || b.Mentions(JobLabelA))
        {
            findings.Add($"'{FolderB}/{ProjectFile}' now holds A's content: {b}");
        }
        if (!a.Items.Contains(PendingEditA))
        {
            findings.Add($"A's pending edit '{PendingEditA}' never reached '{FolderA}/{ProjectFile}': {a}");
        }
        // The same five data-isolation assertions now cover the supported close-then-open flow.
        Assert.True(findings.Count == 0,
            Report($"Switching {FolderA} -> empty {FolderB} via {route} after an explicit close:", findings));
    }

    /// <summary>GREEN control. When B HAS a project.json, the load replaces Project and
    /// rebuilds Jobs from B's history (<c>RestoreJobHistory</c>). Nothing of A's stays in memory, and B's file
    /// keeps B's meaning. The pending-A-edit facet is deliberately not asserted here; see the
    /// README.</summary>
    [Fact]
    public async Task Control_CloseThenSwitchToFolderWithProject_ReplacesInMemoryProjectAndJobs()
    {
        _h.Js.AddFolder(FolderB, ProjectFolderB());
        await OpenAWithPendingEditAsync();
        await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
        Assert.False(_h.Workspace.IsOpen);

        await SwitchAsync("picker", FolderB);

        Assert.Equal(new[] { GroupB }, _h.State.Project.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(new[] { ItemB }, _h.State.Project.Items.Select(i => i.Name).ToArray());
        Assert.Empty(_h.State.Jobs);
        Assert.Equal(GroupB, _h.State.ActiveGroup?.Name);

        await _h.SettleAutosaveAsync();
        var b = Facts(_h.Js.ReadFile(FolderB, ProjectFile));
        Assert.Contains(GroupB, b.Groups);
        Assert.Contains(ItemB, b.Items);
        Assert.False(b.Mentions(GroupA) || b.Mentions(ItemA) || b.Mentions(PendingEditA) || b.Mentions(JobLabelA),
            $"B's project.json picked up A's content: {b}");
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);
    }
}
