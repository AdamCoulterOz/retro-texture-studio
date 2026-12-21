using TextureStudio.App.Services;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;
using Xunit;

namespace AppWorkflowTests.Fakes;

internal sealed class WorkspaceHarnessInvariantException(string message) : Exception(message);

/// <summary>A REAL StudioState and a REAL WorkspaceService, wired the way Program.cs wires them
/// (same constructor, real ImageCodec / ContentSearchService / Gemini / OpenAI clients /
/// GameCatalog). There are two differences: the IJSRuntime is <see cref="WorkspaceJsRuntime"/>,
/// whose workspace is in-memory and whose root follows interop.js, and the HttpClient's handler
/// is <see cref="WorkspaceRejectingHttpHandler"/>.
///
/// Unlike <see cref="StudioHarness"/>, a workspace DOES open here. That is only through the
/// public <c>OpenWorkspaceAsync</c> / <c>OpenRecentWorkspaceAsync</c> and only onto scripted
/// in-memory folders. No credential is ever set. Key-file reads get a fake empty result.
///
/// Cleanup (<see cref="ReleaseAndSettleAsync"/>, run again by <see cref="DisposeAsync"/>):
/// <list type="number">
/// <item>Open every write gate.</item>
/// <item>Wait for the fake to report no write outstanding.</item>
/// <item>Await every tracked task.</item>
/// <item>Call the public <c>FlushAsync</c>. It cancels the pending debounce and awaits the newest
/// auto-save task. With the workspace closed it writes nothing. With it open it writes
/// project.json once more, in memory.</item>
/// <item>Wait for writes again.</item>
/// </list>
/// Each step is bounded at 3 s. Anything that does not settle is reported as a leak by
/// DisposeAsync (never from a test's own flow), together with any HTTP send or unscripted JS
/// call.</summary>
internal sealed class WorkspaceHarness : IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly object _gate = new();
    private readonly List<Task> _tasks = [];
    private readonly List<string> _leaks = [];
    private bool _disposed;

    public WorkspaceHarness()
    {
        Js = new WorkspaceJsRuntime();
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
        if (Workspace.IsOpen || Js.CallCount != 0)
        {
            throw new WorkspaceHarnessInvariantException(
                "Workspace must start closed with no interop calls.");
        }
    }

    public WorkspaceJsRuntime Js { get; }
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

    /// <summary>Open <paramref name="folder"/> through the public OpenWorkspaceAsync with a
    /// scripted picker answer. Afterwards the load's final <c>Notify()</c> has a debounced
    /// save pending (the <c>finally</c> of <c>LoadFromWorkspaceAsync</c>). Callers settle it
    /// with <see cref="SettleAutosaveAsync"/>.</summary>
    public async Task OpenByPickAsync(string folder)
    {
        Js.QueuePick(folder);
        await Track(State.OpenWorkspaceAsync()).WaitAsync(WorkspaceBounds.Signal);
        Assert.True(Workspace.IsOpen, $"'{folder}' did not open.");
        Assert.Equal(folder, Workspace.Name);
        Assert.Equal(folder, Js.RootName);
        Assert.Empty(Js.UnexpectedCalls);
    }

    /// <summary>Settle the debounce deterministically through the public FlushAsync. It cancels
    /// the pending <c>Task.Delay(1500)</c>, awaits that task, and writes once if open. There is
    /// no clock involved.</summary>
    public Task SettleAutosaveAsync() =>
        Track(State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);

    public async Task ReleaseAndSettleAsync()
    {
        Js.ReleaseAllHolds();
        await WaitForWritesAsync("before draining tracked tasks");

        Task[] tasks;
        lock (_gate)
        {
            tasks = _tasks.ToArray();
        }
        for (var i = 0; i < tasks.Length; i++)
        {
            try
            {
                await tasks[i].WaitAsync(WorkspaceBounds.Settle);
            }
            catch
            {
                // The workflow's own outcome. Tests assert what they need before cleanup.
            }
            if (!tasks[i].IsCompleted)
            {
                AddLeak($"tracked task #{i} did not settle within {WorkspaceBounds.Settle}");
            }
        }

        var flush = State.FlushAsync();
        try
        {
            await flush.WaitAsync(WorkspaceBounds.Settle);
        }
        catch
        {
            // Outcome not asserted. Only settling matters here.
        }
        if (!flush.IsCompleted)
        {
            AddLeak($"cleanup FlushAsync did not settle within {WorkspaceBounds.Settle}");
        }
        Js.ReleaseAllHolds();
        await WaitForWritesAsync("after cleanup flush");
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        await ReleaseAndSettleAsync();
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
        if (Js.UnexpectedCalls is { Count: > 0 } unexpected)
        {
            problems.Add($"unscripted JS call(s): {string.Join("; ", unexpected)}");
        }
        if (Js.OutstandingWrites != 0)
        {
            problems.Add($"{Js.OutstandingWrites} fake write(s) still outstanding");
        }
        if (problems.Count > 0)
        {
            throw new WorkspaceHarnessInvariantException(
                "WorkspacePersistenceTests harness invariant(s) violated: " + string.Join(" | ", problems));
        }
    }

    private async Task WaitForWritesAsync(string when)
    {
        try
        {
            await Js.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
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
