using System.Diagnostics;
using System.Text.Json;
using AppWorkflowTests.Fakes;
using Microsoft.JSInterop;
using TextureStudio.App.Services;
using TextureStudio.Core.Model;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace AppWorkflowTests;

/// <summary>Project-file load failures must never overwrite the project that failed to load.
/// Driven only through public StudioState / WorkspaceService members (<c>OpenWorkspaceAsync</c>,
/// <c>Notify</c>, <c>FlushAsync</c>, <c>CloseWorkspaceAsync</c>, <c>Project</c>, <c>Banner</c>,
/// <c>LoadingStep</c>) over the in-memory <see cref="ProjectLoadJsRuntime"/> (which wraps the
/// strict <see cref="WorkspaceJsRuntime"/>) and a refusing HTTP handler. No reflection, no copied
/// production code, no real files.
///
/// Source facts (StudioState.cs before the fix; historical defect rationale, line numbers have
/// drifted). The load now reads project.json strictly, catches a read or parse failure, keeps
/// project saving disabled and sets a visible failure instead of rethrowing:
/// <list type="bullet">
/// <item><c>LoadFromWorkspaceAsync</c> (5446-5459) has no catch. Its <c>finally</c> clears
/// <c>LoadingStep</c> and calls <c>Notify()</c> on EVERY exit, a throw included.</item>
/// <item><c>Notify()</c> (1375-1379) calls <c>ScheduleAutoSave()</c>, which arms a 1.5 s debounce
/// whenever <c>workspace.IsOpen</c> (5549-5573). The picker already set IsOpen.</item>
/// <item><c>LoadFromWorkspaceCoreAsync</c> (5461-5482) replaces <c>Project</c> only after
/// <c>ReadAsync("project.json")</c> returned bytes AND <c>JsonSerializer.Deserialize</c>
/// succeeded. A throw from either leaves the blank <c>new Project()</c> in memory.</item>
/// <item><c>WriteProjectWhileGatedAsync</c> (5625-5647) guards only on epoch, IsOpen and
/// WritesBlocked. Nothing records that this session's load failed.</item>
/// <item><c>OpenWorkspaceAsync</c> (5193-5215) has no catch, so the load's exception reaches the
/// caller; the workspace stays open.</item>
/// </list>
///
/// Historical red baseline (pre-fix source): 2 RED (truncated project.json; wsRead rejection),
/// 3 GREEN (fake control, valid-project control, empty-folder control). All five passed in the
/// latest local AppWorkflowTests run. Nothing is fixed here.
///
/// NOT proven here: real filesystem permissions or browser behaviour. interop.js's default
/// wsRead returns null on any browser failure, but the load uses strict mode, which returns null
/// only for NotFoundError and rejects otherwise. The scripted rejection stands in for that at the
/// C# boundary; see <see cref="ProjectLoadJsRuntime"/>.</summary>
public sealed class ProjectLoadFailureTests : IAsyncLifetime
{
    private const string FolderTruncated = "pl-truncated";
    private const string FolderReadRejects = "pl-read-rejects";
    private const string FolderValid = "pl-valid";
    private const string FolderEmpty = "pl-empty";
    private const string NewProjectItem = "pl-new-project-item";
    private const string ValidEdit = "pl-valid-edit";

    private readonly ProjectLoadHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    // ------------------------------------------------------------------------------------
    // Fixtures
    // ------------------------------------------------------------------------------------

    /// <summary>A normal, accidentally truncated save: the first half of a valid tiny
    /// project.json (one group, one item, one tile), as an interrupted write or a partial sync
    /// leaves it. Any proper prefix of a JSON object is incomplete; the test checks that the
    /// production serializer really rejects it before relying on it.</summary>
    private static byte[] TruncatedProjectJson()
    {
        var full = ProjectFolderA()[ProjectFile];
        return full[..(full.Length / 2)];
    }

    private static string Report(string headline, List<string> findings) =>
        headline + Environment.NewLine + string.Join(Environment.NewLine, findings.Select(f => " - " + f));

    /// <summary>Describe stored bytes without assuming they parse: the ORIGINAL truncated bytes
    /// do not, and <see cref="WorkspaceProjectFacts"/> would throw on them.</summary>
    private static string Describe(byte[]? bytes, byte[] original)
    {
        if (bytes is null)
        {
            return "absent";
        }
        if (SameBytes(original, bytes))
        {
            return $"the original {bytes.Length} bytes (unchanged)";
        }
        try
        {
            return WorkspaceProjectFacts.Of(bytes).ToString();
        }
        catch (JsonException)
        {
            return $"{bytes.Length} bytes that are neither the original nor valid project JSON";
        }
    }

    // ------------------------------------------------------------------------------------
    // Fake control
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN. Pins the wrapper: a scripted wsRead path rejects with a JSException and
    /// leaves the store alone; other reads pass through (present → bytes, absent → null, as
    /// interop.js); unknown identifiers are refused and recorded by the inner strict fake. Uses
    /// its own runtime so the harness's invariants stay clean.</summary>
    [Fact]
    public async Task Control_ProjectLoadFake_RejectsOnlyScriptedRead_AndRefusesUnknownCalls()
    {
        var inner = new WorkspaceJsRuntime();
        inner.AddFolder("pl-control", new Dictionary<string, byte[]>
        {
            [ProjectFile] = [1, 2, 3],
            ["other.bin"] = [4],
        });
        inner.QueuePick("pl-control");
        var js = new ProjectLoadJsRuntime(inner);
        js.FailReadsOf(ProjectFile);
        var ws = new WorkspaceService(js);

        Assert.True(await ws.PickAsync().WaitAsync(WorkspaceBounds.Signal));
        await Assert.ThrowsAsync<JSException>(() => ws.ReadAsync(ProjectFile).WaitAsync(WorkspaceBounds.Signal));
        Assert.True(SameBytes([4], await ws.ReadAsync("other.bin").WaitAsync(WorkspaceBounds.Signal)));
        Assert.Null(await ws.ReadAsync("missing.bin").WaitAsync(WorkspaceBounds.Signal));
        Assert.True(SameBytes([1, 2, 3], inner.ReadFile("pl-control", ProjectFile)),
            "A scripted read rejection must not touch the stored file.");
        Assert.Equal(new[] { ProjectFile, "other.bin", "missing.bin" }, js.ReadPaths.ToArray());
        Assert.Equal(new[] { ProjectFile }, js.ScriptedFailures.ToArray());

        await Assert.ThrowsAsync<UnexpectedWorkspaceJsCallException>(() => ws.HasStoredHandleAsync());
        Assert.Single(js.AllUnexpectedCalls);
        Assert.Empty(inner.Writes(ProjectFile));
        Assert.Equal(0, inner.OutstandingWrites);
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);
    }

    // ------------------------------------------------------------------------------------
    // Controls: a successful load persists; a genuinely empty folder starts a new project
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN control, and a guard on the fix: after a SUCCESSFUL load, edits must
    /// still reach project.json via Flush and Close. A "fix" that simply stops all writes would
    /// make the red tests pass and turn this one red.</summary>
    [Fact]
    public async Task Control_ValidProject_LoadsAndPersistsEditsNormally()
    {
        _h.Js.Inner.AddFolder(FolderValid, ProjectFolderA());
        await _h.OpenByPickAsync(FolderValid);

        Assert.Contains(GroupA, _h.State.Project.Groups.Select(g => g.Name));
        Assert.Contains(ItemA, _h.State.Project.Items.Select(i => i.Name));
        Assert.Equal(GroupA, _h.State.ActiveGroup?.Name);
        Assert.Null(_h.State.LoadingStep);
        Assert.Contains(ProjectFile, _h.Js.ReadPaths);

        _h.State.Project.Items.Add(new TileItem { Id = ValidEdit, Name = ValidEdit });
        _h.State.Notify();
        await _h.Track(_h.State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);
        await _h.Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        var flushed = WorkspaceProjectFacts.Of(_h.Js.Inner.ReadFile(FolderValid, ProjectFile));
        Assert.Contains(GroupA, flushed.Groups);
        Assert.Contains(ItemA, flushed.Items);
        Assert.Contains(ValidEdit, flushed.Items);

        await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
        await _h.Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        Assert.False(_h.Workspace.IsOpen);
        var closed = WorkspaceProjectFacts.Of(_h.Js.Inner.ReadFile(FolderValid, ProjectFile));
        Assert.Contains(GroupA, closed.Groups);
        Assert.Contains(ValidEdit, closed.Items);

        Assert.NotEmpty(_h.Js.Inner.Writes(ProjectFile));
        Assert.All(_h.Js.Inner.Writes(ProjectFile), w => Assert.Equal(FolderValid, w.Folder));
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);
    }

    /// <summary>GREEN control, and a guard on the fix: a folder with NO project.json is how a new
    /// project starts. wsRead answers null (absent), the load completes, and the first edit
    /// creates project.json. A fix must keep this path working.
    ///
    /// Limit: this control covers only the absent case. Historically wsRead also answered null
    /// for a file that existed but could not be read, so neither this control nor production
    /// could tell those apart. The load now reads project.json strictly, where only NotFoundError
    /// answers null.</summary>
    [Fact]
    public async Task Control_EmptyFolder_PermitsCreatingANewProject()
    {
        _h.Js.Inner.AddFolder(FolderEmpty);
        await _h.OpenByPickAsync(FolderEmpty);

        Assert.Contains(ProjectFile, _h.Js.ReadPaths);
        Assert.Empty(_h.Js.ScriptedFailures);
        Assert.Empty(_h.State.Project.Items);
        Assert.Empty(_h.State.Project.Groups);
        Assert.Null(_h.State.LoadingStep);

        _h.State.Project.Items.Add(new TileItem { Id = NewProjectItem, Name = NewProjectItem });
        _h.State.Notify();
        await _h.Track(_h.State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);
        await _h.Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        var created = WorkspaceProjectFacts.Of(_h.Js.Inner.ReadFile(FolderEmpty, ProjectFile));
        Assert.True(created.Present, "The first save of a new project should create project.json.");
        Assert.Contains(NewProjectItem, created.Items);

        await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
        await _h.Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        Assert.Contains(NewProjectItem,
            WorkspaceProjectFacts.Of(_h.Js.Inner.ReadFile(FolderEmpty, ProjectFile)).Items);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);
    }

    // ------------------------------------------------------------------------------------
    // Failed loads must leave project.json byte-for-byte untouched
    // ------------------------------------------------------------------------------------

    private sealed record FailedLoadObservation(
        Exception? OpenError,
        bool OpenAfterLoad,
        string? BannerAfterLoad,
        string? LoadingStepAfterLoad,
        byte[]? StoredAfterOpen,
        WorkspaceWriteRecord? DebouncedWrite,
        TimeSpan DebouncedWriteAt,
        byte[]? StoredAfterWindow,
        byte[]? StoredAfterFlush,
        byte[]? StoredAfterClose,
        IReadOnlyList<WorkspaceWriteRecord> ProjectWritesToFolder);

    /// <summary>Open <paramref name="folder"/> (whose load is expected to fail), then observe its
    /// project.json in four phases, each bounded: right after the open returns; after a debounce
    /// window &gt; 1.5 s (3 s from the open's return, which is after the load's final Notify); after
    /// an explicit public FlushAsync; after an explicit public CloseWorkspaceAsync. All of this
    /// happens BEFORE harness cleanup.</summary>
    private async Task<FailedLoadObservation> OpenFailingLoadAndObserveAsync(string folder)
    {
        var firstWrite = _h.Js.Inner.NextWriteStarted(ProjectFile);

        var openError = await _h.OpenByPickCapturingAsync(folder);
        var window = Stopwatch.StartNew();
        var openAfterLoad = _h.Workspace.IsOpen;
        var banner = _h.State.Banner;
        var loadingStep = _h.State.LoadingStep;
        var storedAfterOpen = _h.Js.Inner.ReadFile(folder, ProjectFile);

        var debounced = await WorkspaceBounds.SignalOrNullAsync(
            firstWrite, WorkspaceBounds.DebounceObservation - window.Elapsed);
        var debouncedAt = window.Elapsed;
        await _h.Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        var storedAfterWindow = _h.Js.Inner.ReadFile(folder, ProjectFile);

        await _h.Track(_h.State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);
        await _h.Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        var storedAfterFlush = _h.Js.Inner.ReadFile(folder, ProjectFile);

        await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
        await _h.Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        var storedAfterClose = _h.Js.Inner.ReadFile(folder, ProjectFile);

        return new FailedLoadObservation(
            openError, openAfterLoad, banner, loadingStep, storedAfterOpen,
            debounced, debouncedAt, storedAfterWindow, storedAfterFlush, storedAfterClose,
            _h.Js.Inner.Writes(ProjectFile).Where(w => w.Folder == folder).ToArray());
    }

    /// <summary>Every fact a non-destructive failed load must satisfy. The file check is
    /// byte-for-byte against the ORIGINAL, plus "no project.json write into this folder at all",
    /// so a write that "repairs" the file into valid JSON (the blank default project) is a
    /// finding, never a pass.</summary>
    private static List<string> DataLossFindings(string folder, byte[] original, FailedLoadObservation o)
    {
        var findings = new List<string>();
        if (o.OpenError is null && o.BannerAfterLoad is null)
        {
            findings.Add("the failed load surfaced nothing: OpenWorkspaceAsync returned normally and no banner was set");
        }
        if (o.LoadingStepAfterLoad is not null)
        {
            findings.Add($"the loading overlay was left up: '{o.LoadingStepAfterLoad}'");
        }
        void Phase(string when, byte[]? stored)
        {
            if (!SameBytes(original, stored))
            {
                findings.Add($"{when}, '{folder}/{ProjectFile}' holds {Describe(stored, original)}, " +
                             $"not the original {original.Length} bytes");
            }
        }
        Phase("right after the failed open returned", o.StoredAfterOpen);
        if (o.DebouncedWrite is { } stray)
        {
            findings.Add($"a debounced project.json write (#{stray.Sequence}) started " +
                         $"{o.DebouncedWriteAt.TotalMilliseconds:F0} ms after the failed open returned, " +
                         $"into '{stray.Folder}': {Describe(stray.Bytes, original)}");
        }
        Phase($"after the {WorkspaceBounds.DebounceObservation.TotalSeconds:F0} s debounce window", o.StoredAfterWindow);
        Phase("after an explicit FlushAsync", o.StoredAfterFlush);
        Phase("after an explicit CloseWorkspaceAsync", o.StoredAfterClose);
        foreach (var w in o.ProjectWritesToFolder)
        {
            findings.Add($"project.json write #{w.Sequence} into '{w.Folder}': {Describe(w.Bytes, original)}");
        }
        return findings;
    }

    private static string Context(FailedLoadObservation o)
    {
        var threw = o.OpenError is null
            ? "nothing"
            : o.OpenError.GetType().Name + ": " + o.OpenError.Message.Split('\n')[0];
        var banner = o.BannerAfterLoad ?? "none";
        return $"(open threw: {threw}; workspace open after load: {o.OpenAfterLoad}; banner: {banner})";
    }

    /// <summary>Historically RED (pre-fix source); passed in the latest local run. The folder
    /// holds an accidentally truncated project.json. Before the fix, <c>Deserialize</c> threw
    /// inside the load; <c>Project</c> stayed the blank default; the load's <c>finally</c> →
    /// <c>Notify()</c> armed the debounce because the workspace was open; ~1.5 s later the blank
    /// project was written over the truncated file. Flush and Close each wrote it again.
    ///
    /// PREDICTED FINDINGS on the pre-fix source: the debounced write #1 at ~1500 ms carrying "groups []; items []";
    /// the file differing after the window, after Flush and after Close; writes #1, #2 (Flush) and
    /// #3 (Close's final flush) listed. Not a finding: OpenWorkspaceAsync throwing JsonException
    /// (that counts as a surfaced error).</summary>
    [Fact]
    public async Task TruncatedProjectJson_FailedOpen_NeverOverwritesTheOriginalBytes()
    {
        var original = TruncatedProjectJson();
        Assert.True(original.Length is > 2 and < 4096, $"fixture should be tiny, was {original.Length} bytes");
        Assert.Equal((byte)'{', original[0]);
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<Project>(original));
        _h.Js.Inner.AddFolder(FolderTruncated, new Dictionary<string, byte[]> { [ProjectFile] = original });

        var o = await OpenFailingLoadAndObserveAsync(FolderTruncated);

        // Harness checks first: the load really read the file, and nothing escaped offline.
        Assert.Contains(ProjectFile, _h.Js.ReadPaths);
        Assert.Empty(_h.Js.ScriptedFailures);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);
        Assert.Equal(0, _h.Js.Inner.OutstandingWrites);

        var findings = DataLossFindings(FolderTruncated, original, o);
        Assert.True(findings.Count == 0, Report(
            $"A truncated project.json was overwritten after its load failed {Context(o)}:", findings));
    }

    /// <summary>Historically RED (pre-fix source); passed in the latest local run. The folder
    /// holds a VALID project.json, but the project.json wsRead rejects (a scripted
    /// <see cref="JSException"/>; see <see cref="ProjectLoadJsRuntime"/> for what that rejection
    /// does and does not model). Before the fix, the load threw before <c>Project</c> was
    /// replaced, and the same <c>finally</c> → <c>Notify()</c> → debounce wrote the blank project
    /// over the good file.
    ///
    /// PREDICTED FINDINGS on the pre-fix source: identical in shape to the truncated case. The debounced write
    /// #1 at ~1500 ms replaces A's group/item/tile with "groups []; items []", and Flush and
    /// Close write it again. Not a finding: OpenWorkspaceAsync throwing JSException.</summary>
    [Fact]
    public async Task WsReadRejects_FailedOpen_NeverOverwritesTheExistingProject()
    {
        var original = ProjectFolderA()[ProjectFile];
        Assert.Contains(GroupA, WorkspaceProjectFacts.Of(original).Groups);
        _h.Js.Inner.AddFolder(FolderReadRejects, new Dictionary<string, byte[]> { [ProjectFile] = original });
        _h.Js.FailReadsOf(ProjectFile);

        var o = await OpenFailingLoadAndObserveAsync(FolderReadRejects);

        Assert.Contains(ProjectFile, _h.Js.ScriptedFailures);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);
        Assert.Equal(0, _h.Js.Inner.OutstandingWrites);

        var findings = DataLossFindings(FolderReadRejects, original, o);
        Assert.True(findings.Count == 0, Report(
            $"An existing project.json was overwritten after reading it failed {Context(o)}:", findings));
    }
}
