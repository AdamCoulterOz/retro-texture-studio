using System.Text.Json;
using AppWorkflowTests.Fakes;
using TextureStudio.Core.Model;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace AppWorkflowTests;

/// <summary>A style reference whose <c>style-refs/</c> write is in flight across a workspace
/// close. This runs on the REAL StudioState (linked, net10) through public members only:
/// <c>OpenWorkspaceAsync</c>, <c>CloseWorkspaceAsync</c>, <c>FlushAsync</c>,
/// <c>AddStyleRefAsync</c>, <c>StyleRefUrl</c>, <c>Project</c>. There is no reflection and no
/// copied production code. It uses the existing <see cref="CloseBoundaryHarness"/> unchanged:
/// in-memory folders, the timestamped write parked by <c>HoldNextWriteWhere</c>, and an
/// HttpClient whose only handler refuses every send.
///
/// Source facts these rest on (StudioState.cs as read for this file):
/// <list type="bullet">
/// <item><c>AddStyleRefAsync</c> checks only <c>workspace.IsOpen</c> and
/// <c>WritesBlocked</c>, awaits <c>workspace.WriteAsync("style-refs/{DateTime.Now}.png")</c>,
/// then appends to the CURRENT <c>Project.Generation.StyleRefs</c> and sets
/// <c>_styleRefUrls[file]</c>. It captures no <c>_sessionEpoch</c>, does not call
/// <c>SessionEnded</c> after the await and does not call <c>RefuseWhileClosing</c> first.</item>
/// <item><c>ResetSessionState</c> replaces <c>Project</c> but never clears
/// <c>_styleRefUrls</c>. A load does not clear it either.</item>
/// <item><c>StyleRefUrl</c> returns a cached entry without interop. With no entry it returns
/// null without interop while CLOSED. While OPEN it starts one <c>wsRead</c> of that path.</item>
/// <item>The fake's JS root is captured when a write is issued, and a C# close never clears it.
/// A write issued in A and released later therefore lands in A, whatever is open by then.</item>
/// </list>
///
/// PREDICTED on current source. NOT executed in this authoring session (no build or run was
/// allowed), so every outcome is a source-reading hypothesis:
/// 1 GREEN (same-session control) and 3 RED (released after close, released after close and
/// reopen of an empty folder B, issued while the close's final write is held).</summary>
public sealed class LateReferenceWorkTests : IAsyncLifetime
{
    private const string StyleRefPattern = "style-refs/*.png";

    private readonly CloseBoundaryHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    // ------------------------------------------------------------------------------------
    // Shared setup
    // ------------------------------------------------------------------------------------

    /// <summary>Open the seeded folder A (no key, no images) and settle the load's debounce.</summary>
    private async Task OpenAAsync()
    {
        _h.Store.AddFolder(FolderA, ProjectFolderA());
        await _h.OpenByPickAsync(FolderA);
        await _h.SettleAutosaveAsync();
        Assert.Empty(_h.State.Project.Generation.StyleRefs); // precondition: A has no references
    }

    private static bool IsStyleRef(string path) =>
        path.StartsWith("style-refs/", StringComparison.Ordinal) &&
        path.EndsWith(".png", StringComparison.Ordinal);

    private static string DataUrl(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);

    /// <summary>The public thumbnail lookup for <paramref name="file"/>. A cached entry is
    /// returned without interop. With no entry: no interop while closed; while open, one
    /// fire-and-forget <c>wsRead</c> that the in-memory fake answers synchronously (null for a
    /// file the open folder does not have, so no codec call follows).</summary>
    private string? UrlFor(string file) => _h.State.StyleRefUrl(new StyleRefInfo { File = file });

    private static IReadOnlyList<string> StyleRefFiles(Project project) =>
        project.Generation.StyleRefs.Select(r => r.File).ToArray();

    private static IReadOnlyList<string> PersistedStyleRefs(byte[]? projectJson) =>
        projectJson is null ? [] : StyleRefFiles(JsonSerializer.Deserialize<Project>(projectJson)!);

    private int WsWriteCalls() => _h.Store.Calls.Count(c => c == WorkspaceJsRuntime.WsWrite);

    /// <summary>Await a released AddStyleRefAsync. A cancellation is an acceptable refusal.
    /// Any other fault is returned so the test can report it. A timeout propagates.</summary>
    private static async Task<Exception?> OutcomeOf(Task add)
    {
        try
        {
            await add.WaitAsync(WorkspaceBounds.Settle);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is not TimeoutException)
        {
            return ex;
        }
    }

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

    // ------------------------------------------------------------------------------------
    // 1. Same session: write first, then append (today's behaviour, preserved).
    // ------------------------------------------------------------------------------------

    /// <summary>PREDICTED GREEN (a control, and the baseline the reds depend on). With A open
    /// and no close, the write is issued to A with the given bytes. The reference is NOT listed
    /// while the write is held. After the release it is appended once, with the data URL cached,
    /// and the next flush persists it in A's <c>project.json</c>. So the reds below fail on the
    /// session boundary, not on a missing precondition.</summary>
    [Fact]
    public async Task Control_AddStyleRef_SameSession_WritesThenAppendsAndPersists()
    {
        await OpenAAsync();
        var png = TinyFixtures.Png();
        var pattern = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
        var add = _h.Track(_h.State.AddStyleRefAsync(png));
        WorkspaceWriteHold? hold = null;
        try
        {
            hold = await pattern.Armed.WaitAsync(WorkspaceBounds.Signal);
            var written = await hold.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.Equal(FolderA, written.Folder);
            Assert.True(IsStyleRef(written.Path), written.Path);
            Assert.True(SameBytes(png, written.Bytes));
            Assert.False(add.IsCompleted, "AddStyleRefAsync should be parked in its style-refs/ write");
            Assert.Empty(_h.State.Project.Generation.StyleRefs); // write first, append after

            hold.Release();
            await add.WaitAsync(WorkspaceBounds.Settle);

            var reference = Assert.Single(_h.State.Project.Generation.StyleRefs);
            Assert.Equal(written.Path, reference.File);
            Assert.Equal(DataUrl(png), _h.State.StyleRefUrl(reference)); // cached: no interop
            Assert.True(SameBytes(png, _h.Store.ReadFile(FolderA, written.Path)));

            await _h.SettleAutosaveAsync();
            Assert.Equal(written.Path, Assert.Single(PersistedStyleRefs(_h.Store.ReadFile(FolderA, ProjectFile))));
        }
        finally
        {
            hold?.Release();
            _h.Js.ReleaseAllHolds();
            await SettleQuietlyAsync(add);
        }
        Assert.True(_h.Workspace.IsOpen);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);
    }

    // ------------------------------------------------------------------------------------
    // 2. Released after a completed close: nothing may reach the blank session.
    // ------------------------------------------------------------------------------------

    /// <summary>PREDICTED RED. <c>AddStyleRefAsync</c> is parked in its <c>style-refs/</c> write
    /// to A. The workspace then closes completely (final <c>project.json</c>, reset), and the
    /// write is released. The blank post-close <c>Project</c> must gain no reference, and the
    /// thumbnail cache must not gain a URL for A's file. The file itself already reached A,
    /// because a write already issued is not undone. That is reported, not asserted.
    ///
    /// Current source: after the release, the reference is appended to the reset
    /// <c>Project</c> and its data URL is cached. Notify's auto-save is a no-op (closed), so
    /// nothing more is written.</summary>
    [Fact]
    public async Task AddStyleRef_WriteHeldAcrossClose_DoesNotAppendIntoBlankSession()
    {
        await OpenAAsync();
        var png = TinyFixtures.Png();
        var pattern = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
        var add = _h.Track(_h.State.AddStyleRefAsync(png));
        WorkspaceWriteHold? hold = null;
        string file;
        int projectWritesAtClose;
        Exception? addFault;
        try
        {
            hold = await pattern.Armed.WaitAsync(WorkspaceBounds.Signal);
            var written = await hold.Started.WaitAsync(WorkspaceBounds.Signal);
            file = written.Path;
            Assert.Equal(FolderA, written.Folder);
            Assert.False(add.IsCompleted, "AddStyleRefAsync should be parked in its style-refs/ write");

            await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
            Assert.False(_h.Workspace.IsOpen);
            Assert.Empty(_h.State.Project.Generation.StyleRefs); // the blank project
            Assert.Null(UrlFor(file));                            // closed: no interop
            Assert.False(add.IsCompleted);
            Assert.Empty(PersistedStyleRefs(_h.Store.ReadFile(FolderA, ProjectFile)));
            projectWritesAtClose = _h.Store.Writes(ProjectFile).Count;

            hold.Release();
            addFault = await OutcomeOf(add);
        }
        finally
        {
            hold?.Release();
            _h.Js.ReleaseAllHolds();
            await SettleQuietlyAsync(add);
        }

        Assert.False(_h.Workspace.IsOpen);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls); // not a false green through a refused call

        var landedInA = _h.Store.ReadFile(FolderA, file) is not null;
        var findings = new List<string>();
        if (addFault is not null)
        {
            findings.Add($"AddStyleRefAsync faulted after the release: {addFault.GetType().Name}: {addFault.Message}");
        }
        var blankRefs = StyleRefFiles(_h.State.Project);
        if (blankRefs.Count > 0)
        {
            findings.Add($"the blank post-close Project gained style ref(s) [{string.Join(", ", blankRefs)}] " +
                         $"(the file {(landedInA ? "did" : "did not")} land in '{FolderA}')");
        }
        if (UrlFor(file) is { } url) // still closed: a hit is the stale insert, a miss is no interop
        {
            findings.Add($"the thumbnail cache holds a {url.Length}-char data URL for A's '{file}' after the close");
        }
        if (_h.Store.Writes(ProjectFile).Count != projectWritesAtClose)
        {
            findings.Add("project.json was written after the close");
        }
        // PREDICTED RED: "gained style ref(s) [style-refs/<stamp>.png] (the file did land in 'ws-a')";
        // "thumbnail cache holds a 34-char data URL ...".
        Assert.True(findings.Count == 0,
            Report("A style reference whose write straddled CloseWorkspaceAsync reached the closed session:", findings));
    }

    // ------------------------------------------------------------------------------------
    // 3. Released after close AND reopen of an empty folder B: nothing may reach B.
    // ------------------------------------------------------------------------------------

    /// <summary>PREDICTED RED. As above, but B (empty: no <c>project.json</c>) is opened through
    /// the public picker path before the release, and its load is settled and flushed. B's
    /// in-memory <c>Project</c>, its thumbnail cache and its persisted <c>project.json</c> must
    /// gain nothing of A's.
    ///
    /// Current source: the released continuation appends A's reference to B's <c>Project</c>
    /// and caches its URL. Notify schedules B's debounce, and the flush writes B's
    /// <c>project.json</c> listing a <c>style-refs/</c> file that exists only in A (dangling
    /// in B).</summary>
    [Fact]
    public async Task AddStyleRef_WriteHeldAcrossCloseAndReopen_DoesNotLeakIntoEmptyFolderB()
    {
        _h.Store.AddFolder(FolderB); // empty: no project.json
        await OpenAAsync();
        var png = TinyFixtures.Png();
        var pattern = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
        var add = _h.Track(_h.State.AddStyleRefAsync(png));
        WorkspaceWriteHold? hold = null;
        string file;
        Exception? addFault;
        try
        {
            hold = await pattern.Armed.WaitAsync(WorkspaceBounds.Signal);
            var written = await hold.Started.WaitAsync(WorkspaceBounds.Signal);
            file = written.Path;
            Assert.Equal(FolderA, written.Folder);
            Assert.False(add.IsCompleted, "AddStyleRefAsync should be parked in its style-refs/ write");

            await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
            Assert.False(_h.Workspace.IsOpen);
            Assert.False(add.IsCompleted);

            await _h.OpenByPickAsync(FolderB);
            await _h.SettleAutosaveAsync();
            Assert.Empty(_h.State.Project.Generation.StyleRefs); // precondition: B starts blank
            Assert.Empty(PersistedStyleRefs(_h.Store.ReadFile(FolderB, ProjectFile)));
            Assert.False(add.IsCompleted, "the write should still be parked after B opened");

            hold.Release();
            addFault = await OutcomeOf(add);
            await _h.SettleAutosaveAsync(); // cancels any debounce the release scheduled, writes once
        }
        finally
        {
            hold?.Release();
            _h.Js.ReleaseAllHolds();
            await SettleQuietlyAsync(add);
        }

        Assert.True(_h.Workspace.IsOpen);
        Assert.Equal(FolderB, _h.Workspace.Name);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);

        var inA = _h.Store.ReadFile(FolderA, file) is not null;
        var inB = _h.Store.ReadFile(FolderB, file) is not null;
        var findings = new List<string>();
        if (addFault is not null)
        {
            findings.Add($"AddStyleRefAsync faulted after the release: {addFault.GetType().Name}: {addFault.Message}");
        }
        var memoryRefs = StyleRefFiles(_h.State.Project);
        if (memoryRefs.Count > 0)
        {
            findings.Add($"B's in-memory Project gained A's style ref(s) [{string.Join(", ", memoryRefs)}]");
        }
        var persisted = PersistedStyleRefs(_h.Store.ReadFile(FolderB, ProjectFile));
        if (persisted.Count > 0)
        {
            findings.Add($"'{FolderB}/{ProjectFile}' now lists style ref(s) [{string.Join(", ", persisted)}] " +
                         $"(file present in '{FolderA}': {inA}, in '{FolderB}': {inB})");
        }
        // B is open: a hit is the stale insert; a miss starts one wsRead in B, which is absent.
        if (UrlFor(file) is { } url)
        {
            findings.Add($"B's thumbnail cache holds a {url.Length}-char data URL for A's '{file}'");
        }
        // PREDICTED RED: in-memory ref; B/project.json lists it (in 'ws-a': True, in 'ws-b': False);
        // a cached data URL.
        Assert.True(findings.Count == 0,
            Report($"A style reference whose write straddled close + reopen leaked into '{FolderB}':", findings));
    }

    // ------------------------------------------------------------------------------------
    // 4. Admission: no new reference while the close's final project.json write is held.
    // ------------------------------------------------------------------------------------

    /// <summary>PREDICTED RED. Close is parked in its final <c>project.json</c> write (closing,
    /// workspace still open and writable). A public <c>AddStyleRefAsync</c> must issue no
    /// <c>style-refs/</c> write and change nothing: no reference on the closing
    /// <c>Project</c>, no cached URL. A pattern hold on <c>style-refs/*.png</c> is used only as a
    /// detector. If production issues the write anyway, the test releases it BEFORE the close,
    /// so the observed mutation is the one that would land on the closing session.
    ///
    /// Current source: <c>IsOpen</c> is true and <c>WritesBlocked</c> false, so the write is
    /// issued to A after the close's snapshot was taken (an orphan file A's
    /// <c>project.json</c> never lists). The reference is appended to the closing
    /// <c>Project</c>, and the URL is cached and outlives the close.</summary>
    [Fact]
    public async Task AddStyleRef_WhileCloseFinalWriteHeld_IssuesNoWriteAndNoMutation()
    {
        await OpenAAsync();
        var png = TinyFixtures.Png();
        var finalHold = _h.Store.HoldNextWrite(ProjectFile);
        var close = _h.Track(_h.State.CloseWorkspaceAsync());
        CloseBoundaryPatternHold? detector = null;
        WorkspaceWriteHold? refHold = null;
        Task? add = null;
        Project closingProject;
        int writesIssued;
        string? issuedPath = null;
        string? issuedFolder = null;
        Exception? addFault = null;
        try
        {
            await finalHold.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.False(close.IsCompleted, "Close should be parked in its final project.json write.");
            Assert.True(_h.Workspace.IsOpen);
            Assert.False(_h.Workspace.WritesBlocked);

            closingProject = _h.State.Project;
            Assert.Empty(closingProject.Generation.StyleRefs);
            detector = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
            var wsWritesBefore = WsWriteCalls();

            add = _h.Track(_h.State.AddStyleRefAsync(png));
            writesIssued = WsWriteCalls() - wsWritesBefore; // the call runs synchronously to its first await

            if (detector.Armed.IsCompleted)
            {
                refHold = await detector.Armed.WaitAsync(WorkspaceBounds.Signal);
                var written = await refHold.Started.WaitAsync(WorkspaceBounds.Signal);
                issuedPath = written.Path;
                issuedFolder = written.Folder;
                refHold.Release(); // still before the close: observe the mutation on the closing session
            }
            addFault = await OutcomeOf(add);
            Assert.False(close.IsCompleted, "Close should still be parked while AddStyleRefAsync is observed.");
        }
        finally
        {
            refHold?.Release();
            finalHold.Release();
            await SettleQuietlyAsync(add);
            await SettleQuietlyAsync(close);
        }

        Assert.True(close.IsCompletedSuccessfully);
        Assert.False(_h.Workspace.IsOpen);
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);

        var findings = new List<string>();
        if (addFault is not null)
        {
            findings.Add($"AddStyleRefAsync faulted: {addFault.GetType().Name}: {addFault.Message}");
        }
        if (writesIssued != 0 || issuedPath is not null)
        {
            var listedInA = issuedPath is not null &&
                PersistedStyleRefs(_h.Store.ReadFile(FolderA, ProjectFile)).Contains(issuedPath);
            findings.Add($"{writesIssued} wsWrite call(s) issued while the close's final write was held" +
                         (issuedPath is null ? "" :
                             $": '{issuedPath}' to '{issuedFolder}' (listed in A's final project.json: {listedInA})"));
        }
        var gained = StyleRefFiles(closingProject);
        if (gained.Count > 0)
        {
            findings.Add($"the closing session's Project gained style ref(s) [{string.Join(", ", gained)}]");
        }
        if (issuedPath is not null && UrlFor(issuedPath) is { } url) // closed now: no interop
        {
            findings.Add($"the thumbnail cache holds a {url.Length}-char data URL for '{issuedPath}' after the close");
        }
        // PREDICTED RED: "1 wsWrite call(s) issued ... to 'ws-a' (listed in A's final project.json: False)";
        // "closing session's Project gained style ref(s) [...]"; "thumbnail cache holds ... after the close".
        Assert.True(findings.Count == 0, Report(
            "AddStyleRefAsync was not refused while CloseWorkspaceAsync held its final write:", findings));
    }
}
