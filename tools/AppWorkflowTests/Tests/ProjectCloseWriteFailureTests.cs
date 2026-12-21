using System.Text.Json;
using AppWorkflowTests.Fakes;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using TextureStudio.App.Services;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;
using TextureStudio.Core.Model;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace AppWorkflowTests;

/// <summary>A close whose final project.json write FAILS must not throw away the session it
/// failed to save. This matters more now that the wizard closes the folder before going back to
/// the start screen to choose another.
///
/// Baseline source facts, as read when these tests were written, before the fix
/// (StudioState.cs and WorkspaceService.cs; line numbers drift). The first two items describe
/// that pre-fix baseline, not the current source:
/// <list type="bullet">
/// <item><c>CloseWorkspaceCoreAsync</c> (StudioState.cs ~5633-5681) awaited
/// <c>WriteProjectWhileGatedAsync(epoch)</c> and then, unconditionally, ran
/// <c>workspace.Close()</c>, <c>_sessionEpoch++</c> and <c>ResetSessionState()</c>, which sets
/// <c>Project = new Project()</c>.</item>
/// <item><c>WriteProjectWhileGatedAsync</c> (~6005-6033) completed without a save outcome. It caught a failed
/// <c>wsWrite("project.json")</c>, called <c>ProbeWriteAsync()</c>, set a ⚠ status and returned.
/// It also returned early, writing nothing, when <c>workspace.WritesBlocked</c>, and when
/// <c>!_projectSafeToSave</c> (a failed load). The caller could not tell any of these from a
/// save that landed. (It now returns a <c>ProjectWriteOutcome</c>.)</item>
/// <item><c>WorkspaceService.ProbeWriteAsync</c> (16-24) sets <c>WritesBlocked</c> from the
/// probe. Only the probe, <c>Adopt</c> and <c>Close()</c> (118-122) can change it.</item>
/// <item>The wizard's <c>ReturnToChooseAsync</c> already copes with a close that leaves the
/// folder open. It also copes with a close that throws: it calls <c>Fail</c> and stays where
/// it is.</item>
/// <item>interop.js <c>wsWrite</c> (476-484) has no catch, so a real browser write failure
/// rejects. <c>wsProbeWrite</c> (697-704) answers false on any failure.</item>
/// </list>
///
/// Everything here is local to this file. The test-owned <see cref="WriteFailureJsRuntime"/>
/// wraps the existing strict <see cref="WorkspaceJsRuntime"/>. It rejects <c>project.json</c>
/// writes and answers <c>wsProbeWrite</c> from a script, but only while armed. It forwards every
/// other call to the strict fake, which refuses and records anything it does not mirror. A real
/// <see cref="StudioState"/> and <see cref="WorkspaceService"/> run over it, with the refusing
/// HTTP handler. No real files, providers, keys or browser are involved. Failure is armed only
/// after a valid project has loaded and its load-time debounce has been settled.
///
/// HISTORY: written red-first. On the pre-fix baseline the prediction (not executed then) was
/// 3 GREEN (fake control, normal-close control, failed-load-close control) and 3 RED (both
/// regressions and the recovery case, because the first failed close already closed and reset).
/// The "RED on current source" and PREDICTED FINDINGS notes on each test record that baseline.
/// For current status see tools/REVIEW-AND-VALIDATION.md; the latest recorded AppWorkflowTests
/// run, which includes this file, passed in full.</summary>
public sealed class ProjectCloseWriteFailureTests : IAsyncLifetime
{
    private const string FolderValid = "cwf-a";
    private const string FolderTruncated = "cwf-truncated";
    private const string FolderControl = "cwf-control";
    private const string UnsavedEdit = "cwf-unsaved-edit";

    private readonly Harness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    // ------------------------------------------------------------------------------------
    // Shared steps and observations
    // ------------------------------------------------------------------------------------

    /// <summary>Open the valid project and confirm it loaded. Settle the load's own debounce
    /// through the public FlushAsync, which writes project.json once, unarmed. Return the bytes on
    /// disk at that point. They are the baseline that a failed close must leave untouched.</summary>
    private async Task<byte[]> OpenValidProjectAsync()
    {
        _h.Inner.AddFolder(FolderValid, ProjectFolderA());
        await _h.OpenByPickAsync(FolderValid);
        await _h.SettleAutosaveAsync();
        await _h.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);

        Assert.Null(_h.State.ProjectLoadFailure);
        Assert.False(_h.Workspace.WritesBlocked);
        Assert.Contains(GroupA, _h.State.Project.Groups.Select(g => g.Name));
        Assert.Contains(ItemA, _h.State.Project.Items.Select(i => i.Name));
        var baseline = _h.Inner.ReadFile(FolderValid, ProjectFile);
        Assert.NotNull(baseline);
        Assert.Contains(GroupA, WorkspaceProjectFacts.Of(baseline).Groups);
        Assert.Equal(0, _h.Js.RejectedProjectWrites);
        return baseline!;
    }

    /// <summary>Make an edit the way the UI does (mutate, then Notify). It is pending in the
    /// debounce and is not on disk.</summary>
    private void MakeUnsavedEdit()
    {
        _h.State.Project.Items.Add(new TileItem { Id = UnsavedEdit, Name = UnsavedEdit });
        _h.State.Notify();
        Assert.DoesNotContain(UnsavedEdit,
            WorkspaceProjectFacts.Of(_h.Inner.ReadFile(FolderValid, ProjectFile)).Items);
    }

    private sealed record CloseObservation(
        Exception? Error,
        bool Open,
        string? Name,
        bool WritesBlocked,
        bool EditInMemory,
        bool GroupInMemory,
        string? Banner,
        byte[]? Stored);

    private CloseObservation Observe(Exception? error) => new(
        error,
        _h.Workspace.IsOpen,
        _h.Workspace.Name,
        _h.Workspace.WritesBlocked,
        _h.State.Project.Items.Any(i => i.Name == UnsavedEdit),
        _h.State.Project.Groups.Any(g => g.Name == GroupA),
        _h.State.Banner,
        _h.Inner.ReadFile(FolderValid, ProjectFile));

    private static bool IsWriteWarning(string? banner) =>
        banner is not null && banner.StartsWith('⚠') && banner.Contains(ProjectFile, StringComparison.Ordinal);

    /// <summary>Every fact a close must satisfy when its final project.json write did not land:
    /// the folder stays open, the in-memory project keeps the edit, the disk keeps its bytes, and
    /// a warning stays visible. Throwing from the close is acceptable, because the wizard handles
    /// it. Hanging is not, and <see cref="Harness.CloseCapturingAsync"/> fails on that.</summary>
    private static void DiscardFindings(string when, CloseObservation o, byte[] baseline, List<string> findings)
    {
        if (!o.Open)
        {
            findings.Add($"{when}: the workspace was closed although its final project.json write failed");
        }
        else if (o.Name != FolderValid)
        {
            findings.Add($"{when}: the open workspace is '{o.Name}', not '{FolderValid}'");
        }
        if (!o.EditInMemory)
        {
            findings.Add($"{when}: the unsaved edit '{UnsavedEdit}' is gone from memory (Project was reset)");
        }
        if (!o.GroupInMemory)
        {
            findings.Add($"{when}: the loaded group '{GroupA}' is gone from memory");
        }
        if (!SameBytes(baseline, o.Stored))
        {
            findings.Add($"{when}: '{FolderValid}/{ProjectFile}' changed on disk: " +
                         WorkspaceProjectFacts.Of(o.Stored));
        }
        if (!IsWriteWarning(o.Banner))
        {
            findings.Add($"{when}: no visible ⚠ project.json warning (banner: {o.Banner ?? "none"})");
        }
    }

    private static string Context(CloseObservation o) =>
        $"(close threw: {(o.Error is null ? "nothing" : o.Error.GetType().Name + ": " + o.Error.Message.Split('\n')[0])}; " +
        $"open: {o.Open}; WritesBlocked: {o.WritesBlocked}; banner: {o.Banner ?? "none"})";

    private static string Report(string headline, List<string> findings) =>
        headline + Environment.NewLine + string.Join(Environment.NewLine, findings.Select(f => " - " + f));

    // ------------------------------------------------------------------------------------
    // Fake control
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN. Pins the wrapper on its own runtime, so the harness's invariants are
    /// untouched. While armed, only project.json writes reject. The store is left alone, other
    /// writes pass through, and the probe answers from the script without touching the store.
    /// After restore, everything forwards. Unknown identifiers are refused and recorded by the
    /// inner strict fake.</summary>
    [Fact]
    public async Task Control_WriteFailureFake_RejectsOnlyProjectJsonWrites_AndScriptsProbe()
    {
        var inner = new WorkspaceJsRuntime();
        inner.AddFolder(FolderControl, new Dictionary<string, byte[]> { [ProjectFile] = [1, 2, 3] });
        inner.QueuePick(FolderControl);
        var js = new WriteFailureJsRuntime(inner);
        var ws = new WorkspaceService(js);
        Assert.True(await ws.PickAsync().WaitAsync(WorkspaceBounds.Signal));

        js.FailProjectWrites(probeAnswer: false);
        await Assert.ThrowsAsync<JSException>(() => ws.WriteAsync(ProjectFile, [9]).WaitAsync(WorkspaceBounds.Signal));
        Assert.True(SameBytes([1, 2, 3], inner.ReadFile(FolderControl, ProjectFile)),
            "A rejected project.json write must not touch the stored file.");
        await ws.WriteAsync("other.bin", [4]).WaitAsync(WorkspaceBounds.Signal);
        Assert.True(SameBytes([4], inner.ReadFile(FolderControl, "other.bin")));
        Assert.False(await ws.ProbeWriteAsync().WaitAsync(WorkspaceBounds.Signal));
        Assert.True(ws.WritesBlocked);
        Assert.Null(inner.ReadFile(FolderControl, WorkspaceJsRuntime.ProbeFile));

        js.RestoreWrites();
        Assert.True(await ws.ProbeWriteAsync().WaitAsync(WorkspaceBounds.Signal));
        Assert.False(ws.WritesBlocked);
        await ws.WriteAsync(ProjectFile, [7]).WaitAsync(WorkspaceBounds.Signal);
        Assert.True(SameBytes([7], inner.ReadFile(FolderControl, ProjectFile)));

        Assert.Equal(1, js.RejectedProjectWrites);
        Assert.Equal(new[] { false }, js.ScriptedProbeAnswers.ToArray());
        await Assert.ThrowsAsync<UnexpectedWorkspaceJsCallException>(() => ws.HasStoredHandleAsync());
        Assert.Single(inner.UnexpectedCalls);
        Assert.Equal(0, inner.OutstandingWrites);
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);
    }

    // ------------------------------------------------------------------------------------
    // Controls: a normal close saves and closes; a failed-load close closes without writing
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN control, and a guard on the fix. With nothing armed, close writes the edit
    /// and closes, and memory resets. A "fix" that refuses every close would fail here.</summary>
    [Fact]
    public async Task Control_NormalClose_SavesTheEditAndCloses()
    {
        await OpenValidProjectAsync();
        MakeUnsavedEdit();

        var error = await _h.CloseCapturingAsync();

        Assert.Null(error);
        Assert.False(_h.Workspace.IsOpen);
        var saved = WorkspaceProjectFacts.Of(_h.Inner.ReadFile(FolderValid, ProjectFile));
        Assert.Contains(GroupA, saved.Groups);
        Assert.Contains(UnsavedEdit, saved.Items);
        Assert.All(_h.Inner.Writes(ProjectFile), w => Assert.Equal(FolderValid, w.Folder));
        Assert.DoesNotContain(UnsavedEdit, _h.State.Project.Items.Select(i => i.Name));
        Assert.False(_h.State.Banner is { } banner && banner.StartsWith('⚠'),
            $"A clean close left a warning: {_h.State.Banner}");
        Assert.Equal(0, _h.Js.RejectedProjectWrites);
        Assert.Empty(_h.Js.ScriptedProbeAnswers);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Inner.UnexpectedCalls);
    }

    /// <summary>GREEN control, and a guard on the fix. When project.json failed to LOAD, the
    /// final write is skipped on purpose (<c>!_projectSafeToSave</c>), and close must still
    /// close. Failure is armed with probe=false here as well, so a fix that treats "did not
    /// write" as "failed to save" is caught twice: it would attempt a rejected write, or it
    /// would refuse to close.</summary>
    [Fact]
    public async Task Control_FailedProjectLoad_CloseStillClosesWithoutWriting()
    {
        var full = ProjectFolderA()[ProjectFile];
        var truncated = full[..(full.Length / 2)];
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<Project>(truncated));
        _h.Inner.AddFolder(FolderTruncated, new Dictionary<string, byte[]> { [ProjectFile] = truncated });

        await _h.OpenByPickAsync(FolderTruncated);
        Assert.NotNull(_h.State.ProjectLoadFailure);
        _h.Js.FailProjectWrites(probeAnswer: false);

        var error = await _h.CloseCapturingAsync();

        Assert.Null(error);
        Assert.False(_h.Workspace.IsOpen, "A close after a failed load must still close the folder.");
        Assert.Null(_h.State.ProjectLoadFailure);
        Assert.True(SameBytes(truncated, _h.Inner.ReadFile(FolderTruncated, ProjectFile)),
            "The project.json that failed to load must be left byte-for-byte as it was.");
        Assert.Equal(0, _h.Js.RejectedProjectWrites);
        Assert.Empty(_h.Inner.Writes(ProjectFile));
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Inner.UnexpectedCalls);
    }

    // ------------------------------------------------------------------------------------
    // Regressions: a failed final write must not discard the session
    // ------------------------------------------------------------------------------------

    /// <summary>RED on current source. The final project.json write rejects, and the probe still
    /// says the folder is writable (a one-off failure). Close must leave the workspace open with
    /// the edit in memory, keep the disk bytes unchanged, and show a ⚠ warning.
    ///
    /// PREDICTED FINDINGS today, after the close: "the workspace was closed although its final
    /// project.json write failed", "the unsaved edit 'cwf-unsaved-edit' is gone from memory", and
    /// "the loaded group 'ws-a-group' is gone from memory". The disk check and the warning check
    /// pass today. The banner is still "⚠ Could not write project.json to 'cwf-a': ...", because
    /// the "closed" status that follows is not an error. The close throws nothing.</summary>
    [Fact]
    public async Task FailedFinalWrite_Close_KeepsWorkspaceOpenWithTheEditInMemory()
    {
        var baseline = await OpenValidProjectAsync();
        var writesBeforeArming = _h.Inner.Writes(ProjectFile).Count;
        _h.Js.FailProjectWrites(probeAnswer: true);
        MakeUnsavedEdit();

        var o = Observe(await _h.CloseCapturingAsync());

        Assert.True(_h.Js.RejectedProjectWrites >= 1, "The close never attempted the final project.json write.");
        Assert.Equal(writesBeforeArming, _h.Inner.Writes(ProjectFile).Count);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Inner.UnexpectedCalls);

        var findings = new List<string>();
        DiscardFindings("after the close", o, baseline, findings);
        Assert.True(findings.Count == 0, Report(
            $"A close discarded a session whose final save failed {Context(o)}:", findings));
    }

    /// <summary>RED on current source. The write rejects AND the probe says the folder is not
    /// writable, so <c>WritesBlocked</c> becomes true. A second close must not take the
    /// <c>WritesBlocked</c> early return in <c>WriteProjectWhileGatedAsync</c> as permission to
    /// close and reset. Both closes must leave the session intact.
    ///
    /// PREDICTED FINDINGS today: after close #1, the same three findings as the first regression.
    /// After close #2, the same three again; that close is a no-op on an already closed, reset
    /// session. The harness precondition (at least one probe answered false) holds today: it
    /// comes from close #1's catch.</summary>
    [Fact]
    public async Task FailedFinalWrite_ProbeBlocked_RepeatedClose_DoesNotDiscardViaWritesBlocked()
    {
        var baseline = await OpenValidProjectAsync();
        var writesBeforeArming = _h.Inner.Writes(ProjectFile).Count;
        _h.Js.FailProjectWrites(probeAnswer: false);
        MakeUnsavedEdit();

        var first = Observe(await _h.CloseCapturingAsync());
        var second = Observe(await _h.CloseCapturingAsync());

        Assert.True(_h.Js.RejectedProjectWrites >= 1, "The first close never attempted the final project.json write.");
        Assert.Contains(false, _h.Js.ScriptedProbeAnswers);
        Assert.Equal(writesBeforeArming, _h.Inner.Writes(ProjectFile).Count);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Inner.UnexpectedCalls);

        var findings = new List<string>();
        DiscardFindings("after close #1", first, baseline, findings);
        DiscardFindings("after close #2 (writes still blocked)", second, baseline, findings);
        Assert.True(findings.Count == 0, Report(
            $"Repeated close discarded an unsaved, unwritable session {Context(first)} then {Context(second)}:",
            findings));
    }

    /// <summary>RED on current source; a guard against a fix that simply refuses every close
    /// after a failure. Close #1 fails with probe=false (WritesBlocked). Writes and the probe are
    /// then restored. The retry close must save the edit to project.json and close. On a fixed
    /// close this means re-probing (or re-attempting) rather than trusting the stale
    /// WritesBlocked.
    ///
    /// PREDICTED FINDINGS today: "after close #1: the workspace was closed...", "...the unsaved
    /// edit 'cwf-unsaved-edit' is gone from memory", "...the loaded group 'ws-a-group' is gone
    /// from memory", then "after the retry close: 'cwf-a/project.json' does not contain
    /// 'cwf-unsaved-edit'" (it still holds the baseline bytes). The workspace is closed after the
    /// retry, so that check passes.</summary>
    [Fact]
    public async Task FailedFinalWrite_AfterWritesRestored_RetryCloseSavesTheEditAndCloses()
    {
        await OpenValidProjectAsync();
        _h.Js.FailProjectWrites(probeAnswer: false);
        MakeUnsavedEdit();

        var first = Observe(await _h.CloseCapturingAsync());
        Assert.True(_h.Js.RejectedProjectWrites >= 1, "The first close never attempted the final project.json write.");
        Assert.Contains(false, _h.Js.ScriptedProbeAnswers);

        _h.Js.RestoreWrites();
        var retryError = await _h.CloseCapturingAsync();
        var stored = WorkspaceProjectFacts.Of(_h.Inner.ReadFile(FolderValid, ProjectFile));

        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Inner.UnexpectedCalls);

        var findings = new List<string>();
        if (!first.Open)
        {
            findings.Add("after close #1: the workspace was closed although its final project.json write failed");
        }
        if (!first.EditInMemory)
        {
            findings.Add($"after close #1: the unsaved edit '{UnsavedEdit}' is gone from memory (Project was reset)");
        }
        if (!first.GroupInMemory)
        {
            findings.Add($"after close #1: the loaded group '{GroupA}' is gone from memory");
        }
        if (retryError is not null)
        {
            findings.Add($"the retry close threw {retryError.GetType().Name}: {retryError.Message.Split('\n')[0]}");
        }
        if (_h.Workspace.IsOpen)
        {
            findings.Add("after the retry close: the workspace is still open although writes were restored");
        }
        if (!stored.Items.Contains(UnsavedEdit))
        {
            findings.Add($"after the retry close: '{FolderValid}/{ProjectFile}' does not contain '{UnsavedEdit}' ({stored})");
        }
        if (!stored.Groups.Contains(GroupA))
        {
            findings.Add($"after the retry close: '{FolderValid}/{ProjectFile}' lost '{GroupA}' ({stored})");
        }
        foreach (var w in _h.Inner.Writes(ProjectFile).Where(w => w.Folder != FolderValid))
        {
            findings.Add($"project.json write #{w.Sequence} landed in '{w.Folder}'");
        }
        Assert.True(findings.Count == 0, Report(
            $"A close could not recover the unsaved edit once writes came back {Context(first)}:", findings));
    }

    // ------------------------------------------------------------------------------------
    // Test-owned fakes (nested; no shared fake is modified)
    // ------------------------------------------------------------------------------------

    /// <summary>Wraps the strict <see cref="WorkspaceJsRuntime"/>. While armed by
    /// <see cref="FailProjectWrites"/>:
    /// <list type="bullet">
    /// <item>A well-formed <c>wsWrite("project.json", bytes)</c> returns a faulted task carrying a
    /// <see cref="JSException"/>, as a real JSRuntime delivers a rejected <c>wsWrite</c>. It is
    /// not forwarded, so the store and the inner write log are untouched.</item>
    /// <item>A well-formed <c>wsProbeWrite()</c> answers the scripted bool. It is not forwarded:
    /// the real probe's own write happens inside JS and never crosses back through .NET.</item>
    /// </list>
    /// When not armed, and for every other call at any time, the call is forwarded unchanged.
    /// The inner fake then answers or refuses-and-records it. The wrapper records each call that
    /// reaches it.
    ///
    /// LIMIT: this models a rejection at the interop boundary. It does not model which browser
    /// errors (quota, lost permission, a locked file) produce one, or what the real probe would
    /// say after them.</summary>
    private sealed class WriteFailureJsRuntime(WorkspaceJsRuntime inner) : IJSRuntime
    {
        private readonly object _gate = new();
        private readonly List<string> _calls = [];
        private readonly List<bool> _scriptedProbeAnswers = [];
        private bool _armed;
        private bool _probeAnswer;
        private int _rejectedProjectWrites;

        public void FailProjectWrites(bool probeAnswer)
        {
            lock (_gate)
            {
                _armed = true;
                _probeAnswer = probeAnswer;
            }
        }

        public void RestoreWrites()
        {
            lock (_gate)
            {
                _armed = false;
            }
        }

        public int CallCount
        {
            get { lock (_gate) { return _calls.Count; } }
        }

        public int RejectedProjectWrites
        {
            get { lock (_gate) { return _rejectedProjectWrites; } }
        }

        public IReadOnlyList<bool> ScriptedProbeAnswers
        {
            get { lock (_gate) { return _scriptedProbeAnswers.ToArray(); } }
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            Dispatch<TValue>(identifier, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier, CancellationToken cancellationToken, object?[]? args) =>
            Dispatch<TValue>(identifier, args);

        // Forwarded to the inner fake, which refuses and records them. The signatures match
        // WorkspaceJsRuntime and ProjectLoadJsRuntime exactly, so this compiles whether or not
        // IJSRuntime declares them.
        public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args)
        {
            Record("new " + identifier);
            return inner.InvokeConstructorAsync(identifier, args);
        }

        public ValueTask<IJSObjectReference> InvokeConstructorAsync(
            string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Record("new " + identifier);
            return inner.InvokeConstructorAsync(identifier, cancellationToken, args);
        }

        public ValueTask<TValue> GetValueAsync<TValue>(string identifier)
        {
            Record("get " + identifier);
            return inner.GetValueAsync<TValue>(identifier);
        }

        public ValueTask<TValue> GetValueAsync<TValue>(string identifier, CancellationToken cancellationToken)
        {
            Record("get " + identifier);
            return inner.GetValueAsync<TValue>(identifier, cancellationToken);
        }

        public ValueTask SetValueAsync<TValue>(string identifier, TValue value)
        {
            Record("set " + identifier);
            return inner.SetValueAsync(identifier, value);
        }

        public ValueTask SetValueAsync<TValue>(string identifier, TValue value, CancellationToken cancellationToken)
        {
            Record("set " + identifier);
            return inner.SetValueAsync(identifier, value, cancellationToken);
        }

        private void Record(string identifier)
        {
            lock (_gate)
            {
                _calls.Add(identifier);
            }
        }

        private ValueTask<TValue> Dispatch<TValue>(string identifier, object?[]? args)
        {
            args ??= [];
            lock (_gate)
            {
                _calls.Add(identifier);
                if (_armed
                    && identifier == WorkspaceJsRuntime.WsWrite
                    && typeof(TValue) == typeof(IJSVoidResult)
                    && args is [string path, byte[]]
                    && path == ProjectFile)
                {
                    _rejectedProjectWrites++;
                    return ValueTask.FromException<TValue>(
                        new JSException("scripted: project.json write rejected (ProjectCloseWriteFailureTests)"));
                }
                if (_armed
                    && identifier == WorkspaceJsRuntime.WsProbeWrite
                    && typeof(TValue) == typeof(bool)
                    && args.Length == 0)
                {
                    _scriptedProbeAnswers.Add(_probeAnswer);
                    return new ValueTask<TValue>((TValue)(object)_probeAnswer);
                }
            }
            return inner.InvokeAsync<TValue>(identifier, args);
        }
    }

    /// <summary>A REAL StudioState and WorkspaceService, built with the same constructor call as
    /// the other workspace harnesses, over <see cref="WriteFailureJsRuntime"/> and the refusing
    /// HTTP handler.
    ///
    /// Cleanup runs once, from DisposeAsync, after every test assertion. In order:
    /// <list type="number">
    /// <item>Restore writes, so nothing below can fail and re-arm a debounce.</item>
    /// <item>Drain the tracked tasks.</item>
    /// <item>FlushAsync, which cancels and awaits any pending debounce.</item>
    /// <item>If the workspace is still open (only on a fixed close), close it. That settles the
    /// debounce once more, and with the workspace closed nothing can re-arm.</item>
    /// <item>Wait for writes.</item>
    /// </list>
    /// Each step is bounded at 3 s. A step that does not settle is reported as a leak, together
    /// with HTTP sends, unscripted JS calls and outstanding writes.</summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly HttpClient _client;
        private readonly object _gate = new();
        private readonly List<Task> _tasks = [];
        private readonly List<string> _leaks = [];
        private bool _disposed;

        public Harness()
        {
            Inner = new WorkspaceJsRuntime();
            Js = new WriteFailureJsRuntime(Inner);
            Http = new WorkspaceRejectingHttpHandler();
            _client = new HttpClient(Http, disposeHandler: true);
            Workspace = new WorkspaceService(Js);
            State = new StudioState(
                new ImageCodec(Js),
                new GeminiImageClient(_client),
                new OpenAiImageClient(_client),
                Workspace,
                new ContentSearchService(Js),
                new GameCatalog(),
                _client);
            if (Workspace.IsOpen || Js.CallCount != 0 || Inner.CallCount != 0)
            {
                throw new WorkspaceHarnessInvariantException(
                    "Workspace must start closed with no interop calls.");
            }
        }

        public WorkspaceJsRuntime Inner { get; }
        public WriteFailureJsRuntime Js { get; }
        public WorkspaceRejectingHttpHandler Http { get; }
        public WorkspaceService Workspace { get; }
        public StudioState State { get; }

        public Task Track(Task task)
        {
            lock (_gate)
            {
                _tasks.Add(task);
            }
            return task;
        }

        public async Task OpenByPickAsync(string folder)
        {
            Inner.QueuePick(folder);
            await Track(State.OpenWorkspaceAsync()).WaitAsync(WorkspaceBounds.Signal);
            Assert.True(Workspace.IsOpen, $"'{folder}' did not open.");
            Assert.Equal(folder, Workspace.Name);
            Assert.Equal(folder, Inner.RootName);
            Assert.Empty(Inner.UnexpectedCalls);
        }

        public Task SettleAutosaveAsync() =>
            Track(State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);

        /// <summary>Run the public CloseWorkspaceAsync and return whatever it threw (null for a
        /// normal return). Fails only if it does not FINISH within the bound.</summary>
        public async Task<Exception?> CloseCapturingAsync()
        {
            var close = Track(State.CloseWorkspaceAsync());
            Exception? error = null;
            try
            {
                await close.WaitAsync(WorkspaceBounds.Settle);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            Assert.True(close.IsCompleted, $"CloseWorkspaceAsync did not finish within {WorkspaceBounds.Settle}.");
            await Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
            return error;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            Js.RestoreWrites();
            await WaitForWritesAsync("before draining tracked tasks");

            Task[] tasks;
            lock (_gate)
            {
                tasks = _tasks.ToArray();
            }
            for (var i = 0; i < tasks.Length; i++)
            {
                await SettleAsync(tasks[i], $"tracked task #{i}");
            }

            await SettleAsync(State.FlushAsync(), "cleanup FlushAsync");
            if (Workspace.IsOpen)
            {
                await SettleAsync(State.CloseWorkspaceAsync(), "cleanup CloseWorkspaceAsync");
            }
            await WaitForWritesAsync("after cleanup");
            _client.Dispose();

            var problems = new List<string>();
            lock (_gate)
            {
                problems.AddRange(_leaks);
            }
            if (Http.Sends != 0)
            {
                problems.Add($"{Http.Sends} HTTP send(s) attempted: {string.Join("; ", Http.Attempts)}");
            }
            if (Inner.UnexpectedCalls is { Count: > 0 } unexpected)
            {
                problems.Add($"unscripted JS call(s): {string.Join("; ", unexpected)}");
            }
            if (Inner.OutstandingWrites != 0)
            {
                problems.Add($"{Inner.OutstandingWrites} fake write(s) still outstanding");
            }
            if (problems.Count > 0)
            {
                throw new WorkspaceHarnessInvariantException(
                    "ProjectCloseWriteFailureTests harness invariant(s) violated: " + string.Join(" | ", problems));
            }
        }

        private async Task SettleAsync(Task task, string what)
        {
            try
            {
                await task.WaitAsync(WorkspaceBounds.Settle);
            }
            catch
            {
                // The workflow's own outcome. Tests assert what they need before cleanup.
            }
            if (!task.IsCompleted)
            {
                AddLeak($"{what} did not settle within {WorkspaceBounds.Settle}");
            }
        }

        private async Task WaitForWritesAsync(string when)
        {
            try
            {
                await Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
            }
            catch (TimeoutException)
            {
                AddLeak($"fake writes still outstanding {when}");
            }
        }

        private void AddLeak(string leak)
        {
            lock (_gate)
            {
                _leaks.Add(leak);
            }
        }
    }
}
