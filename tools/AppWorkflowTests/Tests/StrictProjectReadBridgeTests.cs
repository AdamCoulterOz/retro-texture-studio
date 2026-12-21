using AppWorkflowTests.Fakes;
using Microsoft.JSInterop;
using TextureStudio.App.Services;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace AppWorkflowTests;

/// <summary>The C# half of the strict project-file read bridge. The JS half (interop.js
/// <c>wsRead(path, strict = false)</c>) is covered by tools/WorkspaceInteropTests.
///
/// This class pins three facts through the ACTUAL linked WorkspaceService and StudioState:
/// <list type="bullet">
/// <item><c>WorkspaceService.ReadStrictAsync(path)</c> sends <c>wsRead(path, true)</c>.
/// <c>ReadAsync(path)</c> still sends the one-argument legacy call.</item>
/// <item>A rejected strict read reaches the caller as a <see cref="JSException"/>. The service
/// does not turn it into null.</item>
/// <item>A workspace load reads project.json strictly, exactly once and first. Every optional
/// read the load makes (the key files, the ChatGPT plan file, redraws) stays one-argument
/// best-effort.</item>
/// </list>
/// Fakes only: the in-memory <see cref="WorkspaceJsRuntime"/> (which records each wsRead's strict
/// argument as sent, null for an omitted one), <see cref="ProjectLoadJsRuntime"/> for the scripted
/// rejection, and the refusing HTTP handler. No disk, no browser, no credentials.
///
/// NOT proven here: that Blazor marshals the C# <c>true</c> to a JS boolean, or that a browser's
/// rejected promise becomes a JSException. Both are framework behaviour, modelled rather than
/// exercised.
///
/// Expected: 3 GREEN with the strict bridge in place. Without <c>ReadStrictAsync</c> this file
/// does not compile. If the load reverts to <c>ReadAsync("project.json")</c>, the load test goes
/// RED.</summary>
public sealed class StrictProjectReadBridgeTests : IAsyncLifetime
{
    private const string FolderBridge = "srb-bridge";
    private const string FolderLoad = "srb-load";
    private const string StrayRedraw = "redraws/srb-stray.png";

    private readonly ProjectLoadHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    /// <summary>The argument shape each WorkspaceService entry point sends, recorded by the
    /// strict fake. Uses its own runtime, so the harness stays untouched.</summary>
    [Fact]
    public async Task WorkspaceService_ReadStrictSendsTrue_ReadAsyncKeepsOneArgument()
    {
        var inner = new WorkspaceJsRuntime();
        inner.AddFolder(FolderBridge, new Dictionary<string, byte[]>
        {
            [ProjectFile] = [1, 2, 3],
            ["empty.bin"] = [],
        });
        inner.QueuePick(FolderBridge);
        var ws = new WorkspaceService(inner);
        Assert.True(await ws.PickAsync().WaitAsync(WorkspaceBounds.Signal));

        Assert.True(SameBytes([1, 2, 3], await ws.ReadAsync(ProjectFile).WaitAsync(WorkspaceBounds.Signal)));
        Assert.True(SameBytes([1, 2, 3], await ws.ReadStrictAsync(ProjectFile).WaitAsync(WorkspaceBounds.Signal)));
        var empty = await ws.ReadStrictAsync("empty.bin").WaitAsync(WorkspaceBounds.Signal);
        Assert.NotNull(empty);
        Assert.Empty(empty);
        Assert.Null(await ws.ReadStrictAsync("missing.bin").WaitAsync(WorkspaceBounds.Signal));
        Assert.Null(await ws.ReadAsync("missing.bin").WaitAsync(WorkspaceBounds.Signal));

        Assert.Equal(
            new WorkspaceReadCall[]
            {
                new(ProjectFile, null),
                new(ProjectFile, true),
                new("empty.bin", true),
                new("missing.bin", true),
                new("missing.bin", null),
            },
            inner.Reads.ToArray());
        Assert.Empty(inner.UnexpectedCalls);
        Assert.Empty(inner.Writes(ProjectFile));
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);
    }

    /// <summary>A strict read rejected at the interop boundary propagates as the JSException
    /// itself. The stored file is untouched and the store is never consulted.</summary>
    [Fact]
    public async Task WorkspaceService_ReadStrictAsync_PropagatesRejection()
    {
        var inner = new WorkspaceJsRuntime();
        inner.AddFolder(FolderBridge, new Dictionary<string, byte[]> { [ProjectFile] = [1, 2, 3] });
        inner.QueuePick(FolderBridge);
        var js = new ProjectLoadJsRuntime(inner);
        js.FailReadsOf(ProjectFile, "NotAllowedError: scripted strict read refusal");
        var ws = new WorkspaceService(js);
        Assert.True(await ws.PickAsync().WaitAsync(WorkspaceBounds.Signal));

        var error = await Assert.ThrowsAsync<JSException>(
            () => ws.ReadStrictAsync(ProjectFile).WaitAsync(WorkspaceBounds.Signal));
        Assert.Contains("NotAllowedError", error.Message);

        Assert.Equal(new[] { new WorkspaceReadCall(ProjectFile, true) }, js.ReadModes.ToArray());
        Assert.Equal(new[] { ProjectFile }, js.ScriptedFailures.ToArray());
        Assert.Empty(inner.Reads);
        Assert.True(SameBytes([1, 2, 3], inner.ReadFile(FolderBridge, ProjectFile)));
        Assert.Empty(js.AllUnexpectedCalls);
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Http.Sends);
    }

    /// <summary>The real StudioState load: project.json is the first read, the only strict one,
    /// and read exactly once. Every optional read the load makes is one-argument best-effort.
    /// Reads are snapshotted right after the open returns, before cleanup.</summary>
    [Fact]
    public async Task ProjectLoad_ReadsProjectJsonStrict_OptionalReadsStayBestEffort()
    {
        var files = ProjectFolderA();
        files[StrayRedraw] = [9]; // listed under redraws/, read, then skipped: no tile claims it
        _h.Js.Inner.AddFolder(FolderLoad, files);

        await _h.OpenByPickAsync(FolderLoad);
        var reads = _h.Js.Inner.Reads.ToArray();
        var wrapperReads = _h.Js.ReadModes.ToArray();

        Assert.Contains(GroupA, _h.State.Project.Groups.Select(g => g.Name));
        Assert.Contains(ItemA, _h.State.Project.Items.Select(i => i.Name));

        Assert.NotEmpty(reads);
        Assert.Equal(new WorkspaceReadCall(ProjectFile, true), reads[0]);
        Assert.Single(reads, r => r.Path == ProjectFile);
        Assert.Single(reads, r => r.Strict is not null);
        foreach (var optional in new[]
                 {
                     StudioState.ApiKeyFileName,
                     StudioState.OpenAiKeyFileName,
                     StudioState.ChatGptPlanFileName,
                     StrayRedraw,
                 })
        {
            Assert.Contains(new WorkspaceReadCall(optional, null), reads);
        }

        // Nothing was scripted to fail, so the wrapper forwarded every read as it saw it.
        Assert.Equal(wrapperReads, reads);
        Assert.Empty(_h.Js.ScriptedFailures);
        Assert.Empty(_h.Js.AllUnexpectedCalls);
        Assert.Equal(0, _h.Http.Sends);
    }
}
