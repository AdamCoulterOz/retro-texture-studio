using AppWorkflowTests.Fakes;
using Microsoft.JSInterop;
using TextureStudio.App.Services;
using TextureStudio.Core.Model;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace AppWorkflowTests;

/// <summary>Regressions for the chosen safe-open contract. They run on the REAL StudioState and
/// WorkspaceService and use only public members. There is no reflection, and nothing touches
/// the file system, a provider, or the network.
///
/// The contract under test:
/// <list type="bullet">
/// <item>Every public open entry (<c>OpenWorkspaceAsync</c>, <c>OpenRecentWorkspaceAsync</c>,
/// <c>ReconnectWorkspaceAsync</c>) REFUSES while a workspace is already open, or while a close
/// or another open is in flight. A refusal makes no picker or permission JS call, so when an
/// open IS allowed, nothing is awaited before the picker and the click's user activation
/// stays available.</item>
/// <item>The wizard's ReturnToChoose awaits the close/flush before it renders Choose. That is
/// UI, and another worker covers it with bUnit. Here it shows up only as the explicit
/// close-then-open control.</item>
/// <item>An unsuccessful Pick/OpenRecent/Restore on WorkspaceService leaves the current
/// Name/WritesBlocked alone.</item>
/// </list>
///
/// Every attempt is awaited as a plain <see cref="Task"/>, so the tests still compile if
/// <c>OpenWorkspaceAsync</c> later returns <c>Task&lt;bool&gt;</c>. For the picker route the
/// assertions are on IsOpen, Name, the JS root and call counts, never on the return value.
/// How a refusal is signalled (a quiet return, a status message, false, or an exception) is
/// NOT asserted. It must answer within 3 s, must not report success for the recent route, and
/// must have none of the effects listed.
///
/// Expected on the current source: 8 RED, 4 GREEN.
/// RED: already-open picker / recent / reconnect (3), open-in-flight (1), close-in-flight (1),
/// and WorkspaceService unsuccessful pick / recent / restore (3).
/// GREEN: fake control (1), cancel/decline with nothing open, via picker and via recent (2),
/// and explicit close then open empty B (1).</summary>
public sealed class WorkspaceOpenGuardTests : IAsyncLifetime
{
    private const string RecentA = "recent-ws-a";
    private const string RecentB = "recent-ws-b";
    private const string Picker = "picker";
    private const string Recent = "recent";
    private const string Reconnect = "reconnect";
    private const string StillRunning = "still running";
    private static readonly string[] Routes = [Picker, Recent, Reconnect];

    private readonly WorkspaceOpenHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    // ------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------

    private static WorkspaceProjectFacts Facts(byte[]? bytes) => WorkspaceProjectFacts.Of(bytes);

    private static string Report(string headline, List<string> findings) =>
        headline + Environment.NewLine + string.Join(Environment.NewLine, findings.Select(f => " - " + f));

    private static string FirstLine(string s)
    {
        var index = s.IndexOf('\n');
        return index < 0 ? s : s[..index];
    }

    /// <summary>How many of the open-related JS calls the wrapper has seen, plus the total.</summary>
    private sealed record OpenJs(int Picks, int Recents, int Restores, int Probes, int Reads, int Total)
    {
        public OpenJs Minus(OpenJs earlier) => new(
            Picks - earlier.Picks, Recents - earlier.Recents, Restores - earlier.Restores,
            Probes - earlier.Probes, Reads - earlier.Reads, Total - earlier.Total);

        public bool AnyPickerOrPermission => Picks != 0 || Recents != 0 || Restores != 0;

        public override string ToString() =>
            $"pickWorkspace {Picks}, wsOpenRecent {Recents}, restoreWorkspace {Restores}, " +
            $"wsProbeWrite {Probes}, wsRead {Reads}, total {Total}";
    }

    private OpenJs JsCounts() => new(
        _h.Js.CountOf(WorkspaceJsRuntime.PickWorkspace),
        _h.Js.CountOf(WorkspaceJsRuntime.WsOpenRecent),
        _h.Js.CountOf(WorkspaceOpenJsRuntime.RestoreWorkspace),
        _h.Js.CountOf(WorkspaceJsRuntime.WsProbeWrite),
        _h.Js.CountOf(WorkspaceJsRuntime.WsRead),
        _h.Js.CallCount);

    /// <summary>One public open entry. Reconnect is interactive, as the Reconnect button calls
    /// it. The non-interactive path would also call <c>wsHasStored</c>.</summary>
    private Task Attempt(string route)
    {
        switch (route)
        {
            case Picker:
                return _h.State.OpenWorkspaceAsync();
            case Recent:
                return _h.State.OpenRecentWorkspaceAsync(RecentB);
            case Reconnect:
                return _h.State.ReconnectWorkspaceAsync(interactive: true);
            default:
                throw new ArgumentOutOfRangeException(nameof(route), route, "picker | recent | reconnect");
        }
    }

    /// <summary>Bounded await that never throws. It describes how the attempt ended.</summary>
    private static async Task<string> SettleAsync(Task attempt)
    {
        try
        {
            await attempt.WaitAsync(WorkspaceBounds.Signal);
            return attempt is Task<bool> answered ? $"returned {answered.Result}" : "returned";
        }
        catch (TimeoutException) when (!attempt.IsCompleted)
        {
            return StillRunning;
        }
        catch (Exception ex)
        {
            return $"faulted ({ex.GetType().Name}: {FirstLine(ex.Message)})";
        }
    }

    private static void AddRefusalFindings(List<string> findings, string route, string outcome)
    {
        if (outcome == StillRunning)
        {
            findings.Add($"{route}: did not answer within {WorkspaceBounds.Signal.TotalSeconds:F0} s. " +
                         "A refusal must answer at once, not wait.");
        }
        if (route == Recent && outcome == "returned True")
        {
            findings.Add($"{route}: OpenRecentWorkspaceAsync reported success for a refused open.");
        }
    }

    /// <summary>Remember B as a recent project and list it, as the wizard's Choose screen does.
    /// Listing caches the handle (interop.js:379-380), so a later <c>wsOpenRecent</c> would
    /// really move root to B. That is what makes the recent trap bite.</summary>
    private async Task RememberAndListRecentBAsync()
    {
        _h.Js.Inner.RememberRecent(RecentB, FolderB);
        var listed = await _h.Workspace.RecentsAsync().WaitAsync(WorkspaceBounds.Signal);
        Assert.Contains(listed, r => r.Id == RecentB);
    }

    /// <summary>Traps for a refused open. The picker would answer B, and restore would answer
    /// "not granted", which today clears Name. A correct refusal never consumes either.</summary>
    private void ArmTraps()
    {
        _h.Js.Inner.QueuePick(FolderB);
        _h.Js.QueueRestoreRefusal();
    }

    /// <summary>Open A and settle it. Then add a live job and an item, and <c>Notify()</c>, so
    /// the edit is PENDING in the debounce and not yet in A's project.json.</summary>
    private async Task OpenAWithPendingEditAsync()
    {
        _h.Js.Inner.AddFolder(FolderA, ProjectFolderA());
        await _h.OpenByPickAsync(FolderA);
        await _h.SettleAutosaveAsync();
        Assert.Contains(GroupA, Facts(_h.Js.Inner.ReadFile(FolderA, ProjectFile)).Groups);

        var groupA = _h.State.Project.Groups.Single(g => g.Name == GroupA);
        _h.State.Jobs.Add(ReadyJob(groupA, JobLabelA));
        _h.State.Project.Items.Add(new TileItem { Id = PendingEditA, Name = PendingEditA });
        _h.State.Notify();
        Assert.DoesNotContain(PendingEditA, Facts(_h.Js.Inner.ReadFile(FolderA, ProjectFile)).Items);
    }

    /// <summary>B must be byte-for-byte its seed, with no write probe in it.</summary>
    private void AddBUntouchedFindings(List<string> findings, byte[]? seedB)
    {
        var storedB = _h.Js.Inner.ReadFile(FolderB, ProjectFile);
        if (!SameBytes(seedB, storedB))
        {
            findings.Add($"'{FolderB}/{ProjectFile}' was rewritten: {Facts(storedB)}");
        }
        if (_h.Js.Inner.ReadFile(FolderB, WorkspaceJsRuntime.ProbeFile) is not null)
        {
            findings.Add($"a write probe landed in '{FolderB}' (VerifyWorkspaceWritableAsync ran for B).");
        }
    }

    // ------------------------------------------------------------------------------------
    // Fake-model control
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN. Pins the wrapper's behaviour using the real WorkspaceService:
    /// <list type="bullet">
    /// <item>A held picker has not reached the inner fake, so its root has not moved.</item>
    /// <item>A second picker is rejected with a JSException and counted, without being
    /// forwarded.</item>
    /// <item>Release forwards the held picker, which then opens A.</item>
    /// <item>A scripted probe answer is returned, and the next probe is forwarded.</item>
    /// <item>A scripted restore refusal returns null and leaves root alone. An unscripted
    /// restore is refused and recorded.</item>
    /// <item>An unknown identifier is forwarded to the strict inner fake, which refuses and
    /// records it.</item>
    /// </list>
    /// This uses its own runtime, so the harness's invariants stay clean.</summary>
    [Fact]
    public async Task Control_OpenGuardFake_HoldsPicker_RejectsSecond_ScriptsRestoreAndProbe_ForwardsRest()
    {
        var js = new WorkspaceOpenJsRuntime(new WorkspaceJsRuntime());
        js.Inner.AddFolder(FolderA);
        js.Inner.QueuePick(FolderA);
        var ws = new WorkspaceService(js);

        var gate = js.HoldNextPick();
        var first = ws.PickAsync();
        try
        {
            await gate.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.False(first.IsCompleted);
            Assert.Null(js.Inner.RootName);
            Assert.Equal(1, js.UnansweredPickers);
            Assert.Equal(0, js.Inner.CallCount);

            await Assert.ThrowsAsync<JSException>(() => ws.PickAsync());
            Assert.Equal(1, js.RejectedConcurrentPicks);
            Assert.Equal(0, js.Inner.CallCount);
            Assert.Null(js.Inner.RootName);
        }
        finally
        {
            gate.Release();
        }

        Assert.True(await first.WaitAsync(WorkspaceBounds.Signal));
        Assert.Equal(FolderA, ws.Name);
        Assert.Equal(FolderA, js.Inner.RootName);
        Assert.Equal(0, js.UnansweredPickers);

        js.QueueProbeAnswer(false);
        Assert.False(await ws.ProbeWriteAsync().WaitAsync(WorkspaceBounds.Signal));
        Assert.True(ws.WritesBlocked);
        Assert.Null(js.Inner.ReadFile(FolderA, WorkspaceJsRuntime.ProbeFile));
        Assert.True(await ws.ProbeWriteAsync().WaitAsync(WorkspaceBounds.Signal)); // forwarded
        Assert.False(ws.WritesBlocked);
        Assert.NotNull(js.Inner.ReadFile(FolderA, WorkspaceJsRuntime.ProbeFile));

        js.QueueRestoreRefusal();
        Assert.False(await ws.RestoreAsync(interactive: true).WaitAsync(WorkspaceBounds.Signal));
        Assert.Equal(FolderA, js.Inner.RootName);
        Assert.Empty(js.UnexpectedCalls);
        await Assert.ThrowsAsync<UnexpectedWorkspaceOpenJsCallException>(() => ws.RestoreAsync(interactive: true));
        Assert.Single(js.UnexpectedCalls);

        await Assert.ThrowsAsync<UnexpectedWorkspaceJsCallException>(() => ws.HasStoredHandleAsync());
        Assert.Single(js.Inner.UnexpectedCalls);
        Assert.Equal(2, js.AllUnexpectedCalls.Count);

        Assert.Equal(
            new[]
            {
                WorkspaceJsRuntime.PickWorkspace, WorkspaceJsRuntime.PickWorkspace,
                WorkspaceJsRuntime.WsProbeWrite, WorkspaceJsRuntime.WsProbeWrite,
                WorkspaceOpenJsRuntime.RestoreWorkspace, WorkspaceOpenJsRuntime.RestoreWorkspace,
                "studioInterop.wsHasStored",
            },
            js.Calls.ToArray());
        // Only the released picker, the forwarded probe and the unknown call reached the inner fake.
        Assert.Equal(3, js.Inner.CallCount);
        Assert.Equal(0, js.Inner.OutstandingWrites);
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);
    }

    // ------------------------------------------------------------------------------------
    // 1. A is open: every open entry refuses, with no picker or permission call, and A's
    //    state and pending edit survive.
    // ------------------------------------------------------------------------------------

    /// <summary>RED on the current source, via all three routes. The open methods have no
    /// guard. The picker or recent route calls JS, moves root to B, probes B, and loads B's
    /// project over A's in memory. The reconnect route's unsuccessful restore sets
    /// <c>Name = null</c>, so the workspace silently closes and A's pending debounced save is
    /// dropped (<c>WriteProjectWhileGatedAsync</c> returns on <c>!IsOpen</c>). In every route,
    /// A's pending edit never reaches A.</summary>
    [Theory]
    [InlineData(Picker)]
    [InlineData(Recent)]
    [InlineData(Reconnect)]
    public async Task WhileAIsOpen_OpenEntry_IsRefusedWithoutPickerOrPermission_AndAKeepsItsPendingEdit(string route)
    {
        _h.Js.Inner.AddFolder(FolderB, ProjectFolderB());
        var seedB = _h.Js.Inner.ReadFile(FolderB, ProjectFile);
        await RememberAndListRecentBAsync();
        await OpenAWithPendingEditAsync();
        ArmTraps();
        var before = JsCounts();

        var outcome = await SettleAsync(_h.Track(Attempt(route)));

        var delta = JsCounts().Minus(before);
        var open = _h.Workspace.IsOpen;
        var name = _h.Workspace.Name;
        var blocked = _h.Workspace.WritesBlocked;
        var root = _h.Js.Inner.RootName;
        var groups = _h.State.Project.Groups.Select(g => g.Name).ToList();
        var items = _h.State.Project.Items.Select(i => i.Name).ToList();
        var jobs = _h.State.Jobs.Select(j => j.VariantLabel).ToList();
        var active = _h.State.ActiveGroup?.Name;

        await _h.SettleAutosaveAsync();
        var a = Facts(_h.Js.Inner.ReadFile(FolderA, ProjectFile));
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);

        var findings = new List<string>();
        AddRefusalFindings(findings, route, outcome);
        if (delta.AnyPickerOrPermission || delta.Probes != 0)
        {
            findings.Add($"picker/permission/probe JS was called: {delta}");
        }
        if (!open || name != FolderA)
        {
            findings.Add($"the workspace is now {(open ? $"'{name}'" : "closed")}, not '{FolderA}'");
        }
        if (blocked)
        {
            findings.Add("WritesBlocked became true");
        }
        if (root != FolderA)
        {
            findings.Add($"the JS root moved to '{root}'");
        }
        if (!groups.Contains(GroupA) || !items.Contains(ItemA) || !items.Contains(PendingEditA))
        {
            findings.Add($"the in-memory project is no longer A's: groups [{string.Join(", ", groups)}], " +
                         $"items [{string.Join(", ", items)}]");
        }
        if (active != GroupA)
        {
            findings.Add($"ActiveGroup is '{active}', not '{GroupA}'");
        }
        if (!jobs.Contains(JobLabelA))
        {
            findings.Add($"A's job '{JobLabelA}' left the jobs rail");
        }
        if (!a.Items.Contains(PendingEditA))
        {
            findings.Add($"A's pending edit never reached '{FolderA}/{ProjectFile}' after FlushAsync: {a}");
        }
        AddBUntouchedFindings(findings, seedB);
        // PREDICTED RED. Picker/recent: JS called, now 'ws-b', root moved, project and
        // ActiveGroup are B's, A's job gone, pending edit not in A, B rewritten, probe in B.
        // Reconnect: restoreWorkspace called, workspace closed, pending edit not in A.
        Assert.True(findings.Count == 0,
            Report($"With '{FolderA}' open, the {route} entry ({outcome}) was not refused cleanly:", findings));
    }

    // ------------------------------------------------------------------------------------
    // 2. An open is in flight (picker unanswered): a second open, recent or reconnect is
    //    refused with zero JS. Then the first one, released, loads normally.
    // ------------------------------------------------------------------------------------

    /// <summary>RED on the current source. Nothing tracks an open in flight:
    /// <list type="bullet">
    /// <item>The second OpenWorkspaceAsync calls the picker. The wrapper rejects that as
    /// "picker already active".</item>
    /// <item>The recent attempt moves root to B and loads B, while the first picker is still
    /// unanswered.</item>
    /// <item>The reconnect attempt calls restoreWorkspace.</item>
    /// </list>
    /// After release, the first open still loads A, so the post-release facts are expected
    /// to hold even today.</summary>
    [Fact]
    public async Task WhileFirstPickerIsUnanswered_SecondOpenRecentAndReconnect_AreRefusedWithoutJs_ThenFirstLoads()
    {
        _h.Js.Inner.AddFolder(FolderA, ProjectFolderA());
        _h.Js.Inner.AddFolder(FolderB, ProjectFolderB());
        var seedB = _h.Js.Inner.ReadFile(FolderB, ProjectFile);
        await RememberAndListRecentBAsync();
        _h.Js.Inner.QueuePick(FolderA); // the first picker's answer, consumed only on release

        var gate = _h.Js.HoldNextPick();
        var first = _h.Track(_h.State.OpenWorkspaceAsync());
        var findings = new List<string>();
        var outcomes = new List<string>();
        OpenJs delta;
        bool firstDoneWhileHeld;
        bool openWhileHeld;
        string? nameWhileHeld;
        string? rootWhileHeld;
        try
        {
            await gate.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.False(first.IsCompleted, "The first open should be parked in its unanswered picker.");
            Assert.False(_h.Workspace.IsOpen);
            Assert.Null(_h.Js.Inner.RootName);

            _h.Js.QueueRestoreRefusal(); // trap for the reconnect attempt
            var before = JsCounts();
            foreach (var route in Routes)
            {
                var outcome = await SettleAsync(_h.Track(Attempt(route)));
                outcomes.Add($"{route}: {outcome}");
                AddRefusalFindings(findings, route, outcome);
            }
            delta = JsCounts().Minus(before);
            firstDoneWhileHeld = first.IsCompleted;
            openWhileHeld = _h.Workspace.IsOpen;
            nameWhileHeld = _h.Workspace.Name;
            rootWhileHeld = _h.Js.Inner.RootName;
        }
        finally
        {
            gate.Release();
        }

        var firstOutcome = await SettleAsync(first);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);

        if (delta.Total != 0)
        {
            findings.Add($"refused attempts made JS calls while the first picker was unanswered: {delta} " +
                         $"(concurrent pickers rejected by the fake: {_h.Js.RejectedConcurrentPicks})");
        }
        if (firstDoneWhileHeld)
        {
            findings.Add("the first open completed before its picker was answered");
        }
        if (openWhileHeld || rootWhileHeld is not null)
        {
            findings.Add($"while the first picker was unanswered the workspace became " +
                         $"'{nameWhileHeld}' (JS root '{rootWhileHeld}')");
        }
        if (firstOutcome != "returned")
        {
            findings.Add($"after release, the first open {firstOutcome}");
        }
        if (!_h.Workspace.IsOpen || _h.Workspace.Name != FolderA || _h.Js.Inner.RootName != FolderA)
        {
            findings.Add($"after release, the workspace is '{_h.Workspace.Name}' with JS root " +
                         $"'{_h.Js.Inner.RootName}', not '{FolderA}'");
        }
        var groups = _h.State.Project.Groups.Select(g => g.Name).ToList();
        var items = _h.State.Project.Items.Select(i => i.Name).ToList();
        if (!groups.SequenceEqual(new[] { GroupA }) || !items.SequenceEqual(new[] { ItemA }) ||
            _h.State.ActiveGroup?.Name != GroupA)
        {
            findings.Add($"after release, A did not load normally: groups [{string.Join(", ", groups)}], " +
                         $"items [{string.Join(", ", items)}], ActiveGroup '{_h.State.ActiveGroup?.Name}'");
        }
        if (_h.Js.CountOf(WorkspaceJsRuntime.PickWorkspace) != 1)
        {
            findings.Add($"pickWorkspace was called {_h.Js.CountOf(WorkspaceJsRuntime.PickWorkspace)} times, not once");
        }
        AddBUntouchedFindings(findings, seedB);
        // PREDICTED RED: picker 1, wsOpenRecent 1, restoreWorkspace 1 (plus B's probe/load
        // calls) while held; the workspace became 'ws-b' then null; B probed. Post-release
        // facts are expected to hold.
        Assert.True(findings.Count == 0, Report(
            $"Open attempts while the first picker was unanswered ({string.Join("; ", outcomes)}):", findings));
    }

    // ------------------------------------------------------------------------------------
    // 3. A close is in flight (final write held): every open attempt is refused without JS,
    //    and the close, once released, actually completes.
    // ------------------------------------------------------------------------------------

    /// <summary>RED on the current source. CloseWorkspaceAsync is parked in its final
    /// <c>wsWrite</c>. The open entries do not look at <c>_closeTask</c>/<c>_closingWorkspace</c>:
    /// <list type="bullet">
    /// <item>The picker moves root to B, probes B and loads B, all before the close has
    /// finished.</item>
    /// <item>The recent route does the same.</item>
    /// <item>The reconnect route's refused restore clears Name.</item>
    /// </list>
    /// When released, the close still completes, but with a different name, and the root is
    /// left on B.</summary>
    [Fact]
    public async Task WhileCloseFinalWriteIsHeld_OpenAttemptsAreRefusedWithoutJs_AndCloseCompletes()
    {
        _h.Js.Inner.AddFolder(FolderB, ProjectFolderB());
        var seedB = _h.Js.Inner.ReadFile(FolderB, ProjectFile);
        await RememberAndListRecentBAsync();
        _h.Js.Inner.AddFolder(FolderA, ProjectFolderA());
        await _h.OpenByPickAsync(FolderA);
        await _h.SettleAutosaveAsync();

        var hold = _h.Js.Inner.HoldNextWrite(ProjectFile);
        var close = _h.Track(_h.State.CloseWorkspaceAsync());
        var findings = new List<string>();
        var outcomes = new List<string>();
        WorkspaceWriteRecord finalFlush;
        OpenJs delta;
        IReadOnlyList<string> callsWhileHeld;
        bool closeDoneWhileHeld;
        string? nameWhileHeld;
        try
        {
            finalFlush = await hold.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.False(close.IsCompleted, "CloseWorkspaceAsync should be parked in its final wsWrite.");
            Assert.True(_h.Workspace.IsOpen);
            Assert.Equal(FolderA, finalFlush.Folder);
            Assert.Contains(GroupA, Facts(finalFlush.Bytes).Groups);

            ArmTraps();
            var before = JsCounts();
            foreach (var route in Routes)
            {
                var outcome = await SettleAsync(_h.Track(Attempt(route)));
                outcomes.Add($"{route}: {outcome}");
                AddRefusalFindings(findings, route, outcome);
            }
            delta = JsCounts().Minus(before);
            callsWhileHeld = _h.Js.Calls.Skip(before.Total).ToArray();
            closeDoneWhileHeld = close.IsCompleted;
            nameWhileHeld = _h.Workspace.Name;
        }
        finally
        {
            hold.Release();
        }

        var closeOutcome = await SettleAsync(close);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);

        if (delta.Total != 0)
        {
            findings.Add($"refused attempts made JS calls while the close was in flight: {delta} " +
                         $"[{string.Join(", ", callsWhileHeld)}]");
        }
        if (closeDoneWhileHeld)
        {
            findings.Add("CloseWorkspaceAsync completed while its final write was still held");
        }
        if (nameWhileHeld != FolderA)
        {
            findings.Add($"while the close was in flight, Workspace.Name became '{nameWhileHeld}'");
        }
        if (closeOutcome != "returned")
        {
            findings.Add($"after release, CloseWorkspaceAsync {closeOutcome}");
        }
        if (_h.Workspace.IsOpen)
        {
            findings.Add($"after the close, a workspace is open: '{_h.Workspace.Name}'");
        }
        if (_h.Js.Inner.RootName != FolderA)
        {
            findings.Add($"the JS root is '{_h.Js.Inner.RootName}', so an open was carried out during the close");
        }
        var storedA = _h.Js.Inner.ReadFile(FolderA, ProjectFile);
        if (!SameBytes(finalFlush.Bytes, storedA))
        {
            findings.Add($"'{FolderA}/{ProjectFile}' is not the close's final flush: {Facts(storedA)}");
        }
        if (_h.State.Project.Groups.Count != 0 || _h.State.Project.Items.Count != 0)
        {
            findings.Add("after the close, the in-memory project is not the blank slate");
        }
        AddBUntouchedFindings(findings, seedB);
        // PREDICTED RED: JS calls while held (pickWorkspace, wsProbeWrite, wsRead ...,
        // wsOpenRecent, restoreWorkspace), name 'ws-b' then null, root 'ws-b', and B probed.
        // The close itself still completes.
        Assert.True(findings.Count == 0, Report(
            $"Open attempts during an in-flight close ({string.Join("; ", outcomes)}):", findings));
    }

    // ------------------------------------------------------------------------------------
    // 4. A cancelled picker or declined recent, with nothing open, leaves the workspace
    //    closed and does not block the next attempt.
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN on the current source. This keeps a future "open in flight" guard
    /// honest: it must be cleared on the cancel path. The recent decline is modelled by an id
    /// whose handle was not cached (wsOpenRecent answers null), which is the same null a denied
    /// permission prompt gives.</summary>
    [Theory]
    [InlineData(Picker)]
    [InlineData(Recent)]
    public async Task WithNothingOpen_CancelledAttempt_LeavesClosed_AndNextAttemptOpensNormally(string route)
    {
        _h.Js.Inner.AddFolder(FolderA, ProjectFolderA());
        string cancelCall;
        if (route == Picker)
        {
            cancelCall = WorkspaceJsRuntime.PickWorkspace;
            _h.Js.Inner.QueuePick(null);
            Task cancelled = _h.State.OpenWorkspaceAsync();
            await _h.Track(cancelled).WaitAsync(WorkspaceBounds.Signal);
        }
        else
        {
            cancelCall = WorkspaceJsRuntime.WsOpenRecent;
            _h.Js.Inner.RememberRecent(RecentA, FolderA); // remembered, not yet listed
            Assert.False(await _h.Track(_h.State.OpenRecentWorkspaceAsync(RecentA)).WaitAsync(WorkspaceBounds.Signal));
        }

        Assert.False(_h.Workspace.IsOpen);
        Assert.Null(_h.Workspace.Name);
        Assert.False(_h.Workspace.WritesBlocked);
        Assert.Null(_h.Js.Inner.RootName);
        Assert.Equal(new[] { cancelCall }, _h.Js.Calls.ToArray()); // no probe, no read, nothing else
        Assert.Empty(_h.State.Project.Groups);
        Assert.Empty(_h.Js.AllUnexpectedCalls);

        if (route == Picker)
        {
            await _h.OpenByPickAsync(FolderA);
            Assert.Equal(2, _h.Js.CountOf(WorkspaceJsRuntime.PickWorkspace));
        }
        else
        {
            var listed = await _h.Workspace.RecentsAsync().WaitAsync(WorkspaceBounds.Signal);
            Assert.Contains(listed, r => r.Id == RecentA);
            Assert.True(await _h.Track(_h.State.OpenRecentWorkspaceAsync(RecentA)).WaitAsync(WorkspaceBounds.Signal));
            Assert.Equal(2, _h.Js.CountOf(WorkspaceJsRuntime.WsOpenRecent));
        }
        Assert.True(_h.Workspace.IsOpen);
        Assert.Equal(FolderA, _h.Workspace.Name);
        Assert.Equal(FolderA, _h.Js.Inner.RootName);
        Assert.False(_h.Workspace.WritesBlocked);
        Assert.Equal(new[] { GroupA }, _h.State.Project.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(new[] { ItemA }, _h.State.Project.Items.Select(i => i.Name).ToArray());
        Assert.Equal(GroupA, _h.State.ActiveGroup?.Name);

        await _h.SettleAutosaveAsync();
        Assert.Contains(GroupA, Facts(_h.Js.Inner.ReadFile(FolderA, ProjectFile)).Groups);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);
    }

    // ------------------------------------------------------------------------------------
    // 5. WorkspaceService on its own: an unsuccessful Pick / OpenRecent / Restore keeps the
    //    current Name and WritesBlocked.
    // ------------------------------------------------------------------------------------

    /// <summary>RED on the current source, for all three routes. PickAsync, OpenRecentAsync
    /// and RestoreAsync all assign <c>Name = await js...</c> unconditionally
    /// (WorkspaceService.cs:28, 49, 58). A null answer (cancel, no handle, not granted)
    /// therefore closes A in C# while the JS root still points at A. The method must also
    /// report false: it did not open anything. Returning <c>IsOpen</c> (true, for A) would let
    /// a caller go on to verify and reload A as if a new folder had been picked.
    ///
    /// The test uses its own wrapper runtime and a real WorkspaceService. The harness is not
    /// involved.</summary>
    [Theory]
    [InlineData("pick")]
    [InlineData("recent")]
    [InlineData("restore")]
    public async Task WorkspaceService_UnsuccessfulAttempt_PreservesExistingNameAndWritesBlocked(string route)
    {
        var js = new WorkspaceOpenJsRuntime(new WorkspaceJsRuntime());
        js.Inner.AddFolder(FolderA);
        js.Inner.QueuePick(FolderA);
        var ws = new WorkspaceService(js);
        Assert.True(await ws.PickAsync().WaitAsync(WorkspaceBounds.Signal));
        js.QueueProbeAnswer(false); // A is read-only in this browser context
        Assert.False(await ws.ProbeWriteAsync().WaitAsync(WorkspaceBounds.Signal));
        Assert.Equal(FolderA, ws.Name);
        Assert.True(ws.WritesBlocked);
        Assert.Equal(FolderA, js.Inner.RootName);
        var before = js.CallCount;

        bool reported;
        string call;
        switch (route)
        {
            case "pick":
                call = WorkspaceJsRuntime.PickWorkspace;
                js.Inner.QueuePick(null); // user cancels
                reported = await ws.PickAsync().WaitAsync(WorkspaceBounds.Signal);
                break;
            case "recent":
                call = WorkspaceJsRuntime.WsOpenRecent;
                reported = await ws.OpenRecentAsync("never-listed").WaitAsync(WorkspaceBounds.Signal);
                break;
            case "restore":
                call = WorkspaceOpenJsRuntime.RestoreWorkspace;
                js.QueueRestoreRefusal(); // permission not granted
                reported = await ws.RestoreAsync(interactive: true).WaitAsync(WorkspaceBounds.Signal);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(route), route, "pick | recent | restore");
        }

        Assert.Equal(new[] { call }, js.Calls.Skip(before).ToArray());
        Assert.Empty(js.AllUnexpectedCalls);
        Assert.Equal(FolderA, js.Inner.RootName); // the null answer never moved the JS root
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);

        var findings = new List<string>();
        if (reported)
        {
            findings.Add($"{route} reported success for a null answer");
        }
        if (ws.Name != FolderA || !ws.IsOpen)
        {
            findings.Add($"Name became {(ws.Name is null ? "null" : $"'{ws.Name}'")} (IsOpen {ws.IsOpen}) " +
                         $"while the JS root is still '{js.Inner.RootName}'");
        }
        if (!ws.WritesBlocked)
        {
            findings.Add("WritesBlocked was reset to false");
        }
        // PREDICTED RED (all routes): "Name became null (IsOpen False) ...". WritesBlocked
        // stays true today, because only Close()/ProbeWriteAsync touch it.
        Assert.True(findings.Count == 0,
            Report($"WorkspaceService.{route} with a null answer clobbered the open workspace:", findings));
    }

    // ------------------------------------------------------------------------------------
    // 6. Explicit close of A, then open of empty B: A's last edit is persisted, B starts clean.
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN on the current source. This is the sequence the contract routes every
    /// switch through: the wizard awaits the close, then the user picks again. The close's
    /// final flush carries A's pending edit into A. ResetSessionState gives the blank slate,
    /// and loading an empty B keeps it blank, so B's first save holds nothing of A's.</summary>
    [Fact]
    public async Task ExplicitCloseAThenOpenEmptyB_PersistsAPendingEdit_AndStartsBClean()
    {
        _h.Js.Inner.AddFolder(FolderB); // empty: no project.json
        await OpenAWithPendingEditAsync();

        await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
        Assert.False(_h.Workspace.IsOpen);
        Assert.Null(_h.Workspace.Name);
        var aAtClose = _h.Js.Inner.ReadFile(FolderA, ProjectFile);
        var a = Facts(aAtClose);
        Assert.Contains(GroupA, a.Groups);
        Assert.Contains(ItemA, a.Items);
        Assert.Contains(PendingEditA, a.Items);
        Assert.Empty(_h.State.Project.Groups);
        Assert.Empty(_h.State.Project.Items);
        Assert.Empty(_h.State.Jobs);
        Assert.Null(_h.State.ActiveGroup);

        await _h.OpenByPickAsync(FolderB);
        Assert.Empty(_h.State.Project.Groups);
        Assert.Empty(_h.State.Project.Items);
        Assert.Empty(_h.State.Jobs);
        Assert.Null(_h.State.ActiveGroup);

        await _h.SettleAutosaveAsync();
        var b = Facts(_h.Js.Inner.ReadFile(FolderB, ProjectFile));
        Assert.True(b.Present, "B's first save should have written project.json.");
        Assert.Empty(b.Groups);
        Assert.Empty(b.Items);
        Assert.False(b.Mentions(GroupA) || b.Mentions(ItemA) || b.Mentions(PendingEditA) || b.Mentions(JobLabelA),
            $"B's project.json picked up A's content: {b}");
        Assert.True(SameBytes(aAtClose, _h.Js.Inner.ReadFile(FolderA, ProjectFile)),
            "A's project.json changed after its close.");
        Assert.Equal(2, _h.Js.CountOf(WorkspaceJsRuntime.PickWorkspace));
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);
    }
}
