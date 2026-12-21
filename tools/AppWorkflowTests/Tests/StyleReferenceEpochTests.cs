using System.Text.Json;
using System.Text.RegularExpressions;
using AppWorkflowTests.Fakes;
using TextureStudio.Core.Model;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace AppWorkflowTests;

/// <summary>Style-reference SWAP across the session boundary, stale-reference refusal, a clean
/// same-session swap, and unique names for back-to-back additions. Companion to
/// <see cref="LateReferenceWorkTests"/> (which covers Add), on the same unchanged
/// <see cref="CloseBoundaryHarness"/>: the REAL StudioState through public members only
/// (<c>OpenWorkspaceAsync</c>, <c>CloseWorkspaceAsync</c>, <c>FlushAsync</c>,
/// <c>AddStyleRefAsync</c>, <c>SwapStyleRefAsync</c>, <c>RemoveStyleRef</c>,
/// <c>StyleRefUrl</c>, <c>Project</c>, <c>Banner</c>), in-memory folders, writes parked by
/// <c>HoldNextWriteWhere</c>, and an HttpClient whose only handler refuses every send. No
/// reflection, no credentials, no clock waits.
///
/// Fixture bytes are the 8-byte PNG signature plus one tag byte. They are never decoded: every
/// <c>StyleRefUrl</c> lookup below is either a cache hit (Add/Swap cache a base64 data URL
/// directly), made while closed (no interop), or for a path the open folder does not hold
/// (one <c>wsRead</c> answering null, so no codec call follows).
///
/// Source facts these rest on (StudioState.cs as edited alongside this file):
/// <list type="bullet">
/// <item>Add and Swap call <c>RefuseWhileClosing</c> first, capture <c>_sessionEpoch</c> and
/// <c>Project</c> before the <c>style-refs/</c> write, and publish nothing (list, File, cache,
/// status) once <c>SessionEnded</c> after it.</item>
/// <item>Swap refuses, with a <c>⚠</c> banner and no write, a reference that is not (by
/// identity) in the current Project's list; and refuses to publish if it left the list while
/// the write was in flight.</item>
/// <item>New names are <c>style-refs/yyyyMMdd-HHmmss-fff-{32 hex}.png</c>.</item>
/// <item><c>ResetSessionState</c> clears both style-reference preview caches.</item>
/// </list>
///
/// NOT executed in this authoring session (no build or run was allowed). Predicted on the
/// edited source: all GREEN. On the pre-edit source the cross-session swap, both stale-reference
/// refusals and the name test (whenever both calls land in one millisecond) would be RED; the
/// same-session control would be GREEN on both.</summary>
public sealed class StyleReferenceEpochTests : IAsyncLifetime
{
    private const string StyleRefPattern = "style-refs/*.png";

    private static readonly Regex NewStyleRefName =
        new(@"^style-refs/\d{8}-\d{6}-\d{3}-[0-9a-f]{32}\.png$", RegexOptions.CultureInvariant);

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

    /// <summary>The PNG signature plus one distinguishing byte. Never decoded.</summary>
    private static byte[] Png(byte tag) => [.. TinyFixtures.Png(), tag];

    private static bool IsStyleRef(string path) =>
        path.StartsWith("style-refs/", StringComparison.Ordinal) &&
        path.EndsWith(".png", StringComparison.Ordinal);

    private static string DataUrl(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);

    private static IReadOnlyList<string> StyleRefFiles(Project project) =>
        project.Generation.StyleRefs.Select(r => r.File).ToArray();

    /// <summary>(File, Context) pairs persisted in a project.json, in order. Empty when absent.</summary>
    private static IReadOnlyList<(string File, string Context)> Persisted(byte[]? projectJson) =>
        projectJson is null
            ? []
            : JsonSerializer.Deserialize<Project>(projectJson)!.Generation.StyleRefs
                .Select(r => (r.File, r.Context)).ToArray();

    private int WsWriteCalls() => _h.Store.Calls.Count(c => c == WorkspaceJsRuntime.WsWrite);

    private int ProjectWritesTo(string folder) => _h.Store.Writes(ProjectFile).Count(w => w.Folder == folder);

    /// <summary>Add references one at a time in the open session, each write passing straight
    /// through, give each its context, and flush. Returns the list's objects in order.</summary>
    private async Task<IReadOnlyList<StyleRefInfo>> AddUnheldAsync(params string[] contexts)
    {
        for (var i = 0; i < contexts.Length; i++)
        {
            var before = _h.State.Project.Generation.StyleRefs.Count;
            await _h.Track(_h.State.AddStyleRefAsync(Png((byte)(i + 1)))).WaitAsync(WorkspaceBounds.Settle);
            Assert.Equal(before + 1, _h.State.Project.Generation.StyleRefs.Count);
            _h.State.Project.Generation.StyleRefs[^1].Context = contexts[i];
        }
        await _h.SettleAutosaveAsync();
        var refs = _h.State.Project.Generation.StyleRefs.ToArray();
        Assert.Equal(contexts.Length, refs.Select(r => r.File).Distinct(StringComparer.Ordinal).Count());
        return refs;
    }

    /// <summary>Await a released workflow. A cancellation is an acceptable refusal. Any other
    /// fault is returned so the test can report it. A timeout propagates.</summary>
    private static async Task<Exception?> OutcomeOf(Task work)
    {
        try
        {
            await work.WaitAsync(WorkspaceBounds.Settle);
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

    /// <summary>Cleanup only. A task that does not settle is reported by the harness as a leak.</summary>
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

    private void AssertNoSideChannels()
    {
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls); // not a false green through a refused call
    }

    // ------------------------------------------------------------------------------------
    // 1. Swap held across close AND reopen of an empty folder B.
    // ------------------------------------------------------------------------------------

    /// <summary>A's first reference is swapped and the new image's write to A is parked. A then
    /// closes completely (its final project.json still names the ORIGINAL file), empty B opens,
    /// and the write is released. Expected: the new file lands in A and stays there (an issued
    /// write is not undone or deleted); A's reference object keeps its file and context; B's
    /// Project, B's project.json and B's thumbnail cache gain nothing; A's project.json is not
    /// written again.
    ///
    /// Pre-edit source: the release set A's reference to the new file and cached its data URL
    /// in B's session.</summary>
    [Fact]
    public async Task SwapStyleRef_WriteHeldAcrossCloseAndReopen_PublishesNothing()
    {
        _h.Store.AddFolder(FolderB); // empty: no project.json
        await OpenAAsync();
        var refs = await AddUnheldAsync("first context", "second context");
        var target = refs[0];
        var originalFile = target.File;
        var otherFile = refs[1].File;
        var persistedBefore = new[] { (originalFile, "first context"), (otherFile, "second context") };
        Assert.Equal(persistedBefore, Persisted(_h.Store.ReadFile(FolderA, ProjectFile)));

        var swapPng = Png(0x5A);
        var pattern = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
        var swap = _h.Track(_h.State.SwapStyleRefAsync(target, swapPng));
        WorkspaceWriteHold? hold = null;
        string newFile;
        int aProjectWritesAtClose;
        Exception? fault;
        try
        {
            hold = await pattern.Armed.WaitAsync(WorkspaceBounds.Signal);
            var written = await hold.Started.WaitAsync(WorkspaceBounds.Signal);
            newFile = written.Path;
            Assert.Equal(FolderA, written.Folder);
            Assert.NotEqual(originalFile, newFile);
            Assert.False(swap.IsCompleted, "SwapStyleRefAsync should be parked in its style-refs/ write");
            Assert.Equal(originalFile, target.File); // write first, publish after

            await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
            Assert.False(_h.Workspace.IsOpen);
            Assert.False(swap.IsCompleted);
            Assert.Equal(persistedBefore, Persisted(_h.Store.ReadFile(FolderA, ProjectFile)));
            aProjectWritesAtClose = ProjectWritesTo(FolderA);

            await _h.OpenByPickAsync(FolderB);
            await _h.SettleAutosaveAsync();
            Assert.Empty(_h.State.Project.Generation.StyleRefs); // precondition: B starts blank
            Assert.False(swap.IsCompleted, "the write should still be parked after B opened");

            hold.Release();
            fault = await OutcomeOf(swap);
            await _h.SettleAutosaveAsync(); // writes B once more; must still list nothing
        }
        finally
        {
            hold?.Release();
            _h.Js.ReleaseAllHolds();
            await SettleQuietlyAsync(swap);
        }

        Assert.True(_h.Workspace.IsOpen);
        Assert.Equal(FolderB, _h.Workspace.Name);
        AssertNoSideChannels();

        var findings = new List<string>();
        if (fault is not null)
        {
            findings.Add($"SwapStyleRefAsync faulted after the release: {fault.GetType().Name}: {fault.Message}");
        }
        if (target.File != originalFile || target.Context != "first context")
        {
            findings.Add($"A's reference object was changed after A closed: File '{target.File}', Context '{target.Context}'");
        }
        if (StyleRefFiles(_h.State.Project) is { Count: > 0 } inB)
        {
            findings.Add($"B's in-memory Project gained style ref(s) [{string.Join(", ", inB)}]");
        }
        if (Persisted(_h.Store.ReadFile(FolderB, ProjectFile)) is { Count: > 0 } persistedB)
        {
            findings.Add($"'{FolderB}/{ProjectFile}' lists style ref(s) [{string.Join(", ", persistedB.Select(p => p.File))}]");
        }
        // B is open: a hit is the stale insert; a miss starts one wsRead in B, which is absent.
        if (_h.State.StyleRefUrl(new StyleRefInfo { File = newFile }) is { } url)
        {
            findings.Add($"B's thumbnail cache holds a {url.Length}-char data URL for A's '{newFile}'");
        }
        if (ProjectWritesTo(FolderA) != aProjectWritesAtClose)
        {
            findings.Add($"'{FolderA}/{ProjectFile}' was written after A closed");
        }
        if (!SameBytes(swapPng, _h.Store.ReadFile(FolderA, newFile)))
        {
            findings.Add($"the issued write '{newFile}' is not in '{FolderA}' with its bytes (it must not be undone)");
        }
        if (_h.Store.ReadFile(FolderB, newFile) is not null)
        {
            findings.Add($"'{newFile}' also appeared in '{FolderB}'");
        }
        if (_h.Store.ReadFile(FolderA, originalFile) is null)
        {
            findings.Add($"the original '{originalFile}' was removed from '{FolderA}'");
        }
        Assert.True(findings.Count == 0,
            Report("A style-reference swap whose write straddled close + reopen leaked:", findings));
    }

    // ------------------------------------------------------------------------------------
    // 2. Stale references are refused before any write.
    // ------------------------------------------------------------------------------------

    /// <summary>A reference object from closed session A (the lightbox can still hold one) is
    /// swapped while B is open. Expected: no <c>wsWrite</c> at all, a <c>⚠</c> banner, the object
    /// unchanged, B unchanged. A detector hold catches (and releases) a write if one is issued,
    /// so a failure reports what it was rather than hanging.
    ///
    /// Pre-edit source: the write went to B, the closed session's object took B's new path,
    /// and its URL was cached in B.</summary>
    [Fact]
    public async Task SwapStyleRef_ReferenceFromClosedSession_IsRefusedWithoutWrite()
    {
        _h.Store.AddFolder(FolderB);
        await OpenAAsync();
        var stale = (await AddUnheldAsync("stale context"))[0];
        var staleFile = stale.File;
        await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
        await _h.OpenByPickAsync(FolderB);
        await _h.SettleAutosaveAsync();
        Assert.Empty(_h.State.Project.Generation.StyleRefs);
        _h.State.DismissBanner(); // a ⚠ seen below must be this swap's

        var detector = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
        var writesBefore = WsWriteCalls();
        var swap = _h.Track(_h.State.SwapStyleRefAsync(stale, Png(0x5B)));
        var writesIssued = WsWriteCalls() - writesBefore; // runs synchronously to its first await
        string? issuedPath = null;
        Exception? fault;
        try
        {
            if (detector.Armed.IsCompleted)
            {
                var hold = await detector.Armed.WaitAsync(WorkspaceBounds.Signal);
                issuedPath = (await hold.Started.WaitAsync(WorkspaceBounds.Signal)).Path;
                hold.Release();
            }
            fault = await OutcomeOf(swap);
            await _h.SettleAutosaveAsync();
        }
        finally
        {
            _h.Js.ReleaseAllHolds();
            await SettleQuietlyAsync(swap);
        }

        AssertNoSideChannels();
        var findings = new List<string>();
        if (fault is not null)
        {
            findings.Add($"SwapStyleRefAsync faulted: {fault.GetType().Name}: {fault.Message}");
        }
        if (writesIssued != 0 || issuedPath is not null)
        {
            findings.Add($"{writesIssued} wsWrite call(s) issued for a reference B does not list" +
                         (issuedPath is null ? "" : $": '{issuedPath}'"));
        }
        if (stale.File != staleFile || stale.Context != "stale context")
        {
            findings.Add($"the closed session's reference changed: File '{stale.File}', Context '{stale.Context}'");
        }
        if (StyleRefFiles(_h.State.Project) is { Count: > 0 } inB)
        {
            findings.Add($"B's Project gained style ref(s) [{string.Join(", ", inB)}]");
        }
        if (Persisted(_h.Store.ReadFile(FolderB, ProjectFile)) is { Count: > 0 } persistedB)
        {
            findings.Add($"'{FolderB}/{ProjectFile}' lists style ref(s) [{string.Join(", ", persistedB.Select(p => p.File))}]");
        }
        if (_h.State.Banner is not { } banner || !banner.StartsWith('⚠'))
        {
            findings.Add($"no ⚠ refusal on the banner (banner: {_h.State.Banner ?? "<null>"})");
        }
        Assert.True(findings.Count == 0,
            Report("A swap of a reference from a closed session was not refused cleanly:", findings));
    }

    /// <summary>Same session: a reference removed from the list is swapped. Expected: no write,
    /// a <c>⚠</c> banner, the object unchanged and still not listed.
    ///
    /// Pre-edit source: the write was issued and the removed object took the new path.</summary>
    [Fact]
    public async Task SwapStyleRef_RemovedReference_IsRefusedWithoutWrite()
    {
        await OpenAAsync();
        var removed = (await AddUnheldAsync("removed context"))[0];
        var removedFile = removed.File;
        _h.State.RemoveStyleRef(removed);
        Assert.Empty(_h.State.Project.Generation.StyleRefs);
        _h.State.DismissBanner(); // a ⚠ seen below must be this swap's

        var writesBefore = WsWriteCalls();
        var swap = _h.Track(_h.State.SwapStyleRefAsync(removed, Png(0x5C)));
        var writesIssued = WsWriteCalls() - writesBefore;
        var fault = await OutcomeOf(swap);

        AssertNoSideChannels();
        Assert.Null(fault);
        Assert.Equal(0, writesIssued);
        Assert.Equal(removedFile, removed.File);
        Assert.Empty(_h.State.Project.Generation.StyleRefs);
        Assert.StartsWith("⚠", _h.State.Banner);
    }

    /// <summary>Same session: the reference is removed WHILE its swap's write is parked.
    /// Expected: the new file stays in A (issued, not undone), but the removed object is not
    /// re-pointed, the list stays empty, the new file is not cached, and a <c>⚠</c> banner says
    /// nothing was swapped.</summary>
    [Fact]
    public async Task SwapStyleRef_ReferenceRemovedDuringWrite_PublishesNothing()
    {
        await OpenAAsync();
        var target = (await AddUnheldAsync("doomed context"))[0];
        var originalFile = target.File;
        // A FAKE-format image (not the 9-byte fixture): A will hold this file, so the cache
        // probe below may miss and start a real preview fill, which the fake codec answers.
        var swapPng = RevisionFakeImage.Encode(1, 1, RevisionFakeImage.Rgba((1, 2, 3, 255)));
        var pattern = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
        var swap = _h.Track(_h.State.SwapStyleRefAsync(target, swapPng));
        WorkspaceWriteHold? hold = null;
        string newFile;
        Exception? fault;
        try
        {
            hold = await pattern.Armed.WaitAsync(WorkspaceBounds.Signal);
            newFile = (await hold.Started.WaitAsync(WorkspaceBounds.Signal)).Path;
            Assert.False(swap.IsCompleted);
            _h.State.RemoveStyleRef(target);
            _h.State.DismissBanner(); // a ⚠ seen below must be this swap's
            hold.Release();
            fault = await OutcomeOf(swap);
        }
        finally
        {
            hold?.Release();
            _h.Js.ReleaseAllHolds();
            await SettleQuietlyAsync(swap);
        }

        AssertNoSideChannels();
        Assert.Null(fault);
        Assert.Equal(originalFile, target.File);
        Assert.Empty(_h.State.Project.Generation.StyleRefs);
        Assert.True(SameBytes(swapPng, _h.Store.ReadFile(FolderA, newFile)), "the issued write must stay in A");
        Assert.StartsWith("⚠", _h.State.Banner);
        // A stale insert would be a hit on the swap's own base64 data URL. A miss returns null
        // and starts one wsRead + fake preview (a different "data:image/x-revision-fake" URL).
        Assert.NotEqual(DataUrl(swapPng), _h.State.StyleRefUrl(new StyleRefInfo { File = newFile }));
    }

    // ------------------------------------------------------------------------------------
    // 3. Control: a clean same-session swap keeps order and context.
    // ------------------------------------------------------------------------------------

    /// <summary>Three references with contexts; the middle one is swapped with its write parked
    /// and then released, all in one session. Expected: nothing changes while parked; after the
    /// release the list holds the same three objects in the same order, only the middle one's
    /// File changed (to the written path), every context is kept, the new URL is cached, the old
    /// file is not deleted, and the flush persists the new order-preserving list.</summary>
    [Fact]
    public async Task Control_SwapStyleRef_SameSession_KeepsOrderAndContext()
    {
        await OpenAAsync();
        var refs = await AddUnheldAsync("ctx 0", "ctx 1", "ctx 2");
        var files = refs.Select(r => r.File).ToArray();
        var target = refs[1];
        var swapPng = Png(0x5E);
        var pattern = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
        var swap = _h.Track(_h.State.SwapStyleRefAsync(target, swapPng));
        WorkspaceWriteHold? hold = null;
        try
        {
            hold = await pattern.Armed.WaitAsync(WorkspaceBounds.Signal);
            var written = await hold.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.Equal(FolderA, written.Folder);
            Assert.True(SameBytes(swapPng, written.Bytes));
            Assert.Matches(NewStyleRefName, written.Path);
            Assert.DoesNotContain(written.Path, files);
            Assert.False(swap.IsCompleted, "SwapStyleRefAsync should be parked in its style-refs/ write");
            Assert.Equal(files, StyleRefFiles(_h.State.Project)); // write first, publish after

            hold.Release();
            await swap.WaitAsync(WorkspaceBounds.Settle);

            var after = _h.State.Project.Generation.StyleRefs;
            Assert.Equal(3, after.Count);
            for (var i = 0; i < 3; i++)
            {
                Assert.Same(refs[i], after[i]);
            }
            Assert.Equal(new[] { files[0], written.Path, files[2] }, StyleRefFiles(_h.State.Project));
            Assert.Equal(new[] { "ctx 0", "ctx 1", "ctx 2" }, after.Select(r => r.Context).ToArray());
            Assert.Equal(DataUrl(swapPng), _h.State.StyleRefUrl(target)); // cached: no interop
            Assert.True(SameBytes(swapPng, _h.Store.ReadFile(FolderA, written.Path)));
            Assert.NotNull(_h.Store.ReadFile(FolderA, files[1])); // the old image is not deleted

            await _h.SettleAutosaveAsync();
            Assert.Equal(new[] { (files[0], "ctx 0"), (written.Path, "ctx 1"), (files[2], "ctx 2") },
                Persisted(_h.Store.ReadFile(FolderA, ProjectFile)));
        }
        finally
        {
            hold?.Release();
            _h.Js.ReleaseAllHolds();
            await SettleQuietlyAsync(swap);
        }
        Assert.True(_h.Workspace.IsOpen);
        AssertNoSideChannels();
    }

    // ------------------------------------------------------------------------------------
    // 4. Two additions issued back to back get distinct files.
    // ------------------------------------------------------------------------------------

    /// <summary>Two <c>AddStyleRefAsync</c> calls are made back to back in one synchronous run
    /// (each runs to its parked write before returning), so their names are minted microseconds
    /// apart. Expected: two distinct paths in the new format, each file holding its own bytes,
    /// and both listed (in release order) and persisted.
    ///
    /// LIMIT: there is no clock seam, so landing both in the same millisecond is likely but not
    /// forced. The assertion (distinct names) is deterministic on the edited source either way;
    /// on the pre-edit source it fails only when the two stamps coincide. Whether they did is
    /// included in the failure message.</summary>
    [Fact]
    public async Task AddStyleRef_TwoCallsBackToBack_GetDistinctFiles()
    {
        await OpenAAsync();
        var first = Png(0x61);
        var second = Png(0x62);
        var pattern1 = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
        var pattern2 = _h.Js.HoldNextWriteWhere(StyleRefPattern, IsStyleRef);
        var add1 = _h.Track(_h.State.AddStyleRefAsync(first));
        var add2 = _h.Track(_h.State.AddStyleRefAsync(second));
        WorkspaceWriteHold? hold1 = null;
        WorkspaceWriteHold? hold2 = null;
        try
        {
            hold1 = await pattern1.Armed.WaitAsync(WorkspaceBounds.Signal);
            hold2 = await pattern2.Armed.WaitAsync(WorkspaceBounds.Signal);
            var w1 = await hold1.Started.WaitAsync(WorkspaceBounds.Signal);
            var w2 = await hold2.Started.WaitAsync(WorkspaceBounds.Signal);
            Assert.True(SameBytes(first, w1.Bytes));
            Assert.True(SameBytes(second, w2.Bytes));

            static string Stamp(string path) =>
                path.Length >= "style-refs/".Length + 19 ? path.Substring("style-refs/".Length, 19) : path;
            Assert.True(w1.Path != w2.Path,
                $"both additions were written to '{w1.Path}' (same millisecond stamp: {Stamp(w1.Path) == Stamp(w2.Path)})");
            Assert.Matches(NewStyleRefName, w1.Path);
            Assert.Matches(NewStyleRefName, w2.Path);
            Assert.Empty(_h.State.Project.Generation.StyleRefs); // nothing listed while parked

            hold1.Release();
            await add1.WaitAsync(WorkspaceBounds.Settle);
            hold2.Release();
            await add2.WaitAsync(WorkspaceBounds.Settle);

            Assert.Equal(new[] { w1.Path, w2.Path }, StyleRefFiles(_h.State.Project));
            Assert.True(SameBytes(first, _h.Store.ReadFile(FolderA, w1.Path)));
            Assert.True(SameBytes(second, _h.Store.ReadFile(FolderA, w2.Path)));
            Assert.Equal(DataUrl(first), _h.State.StyleRefUrl(_h.State.Project.Generation.StyleRefs[0]));
            Assert.Equal(DataUrl(second), _h.State.StyleRefUrl(_h.State.Project.Generation.StyleRefs[1]));

            await _h.SettleAutosaveAsync();
            Assert.Equal(new[] { w1.Path, w2.Path },
                Persisted(_h.Store.ReadFile(FolderA, ProjectFile)).Select(p => p.File).ToArray());
        }
        finally
        {
            hold1?.Release();
            hold2?.Release();
            _h.Js.ReleaseAllHolds();
            await SettleQuietlyAsync(add1);
            await SettleQuietlyAsync(add2);
        }
        Assert.True(_h.Workspace.IsOpen);
        AssertNoSideChannels();
    }
}
