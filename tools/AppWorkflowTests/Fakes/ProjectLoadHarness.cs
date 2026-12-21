using TextureStudio.App.Services;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;
using Xunit;

namespace AppWorkflowTests.Fakes;

/// <summary>A REAL StudioState and a REAL WorkspaceService, built with the same constructor
/// call as <see cref="WorkspaceHarness"/> and <see cref="WorkspaceOpenHarness"/>. The only
/// difference is the IJSRuntime: here it is <see cref="ProjectLoadJsRuntime"/>, wrapping a fresh
/// strict <see cref="WorkspaceJsRuntime"/>. The HttpClient's only handler is
/// <see cref="WorkspaceRejectingHttpHandler"/>. No credential is ever set; key-file reads get the
/// inner fake's fake-empty answer.
///
/// Cleanup (<see cref="ReleaseAndSettleAsync"/>, run again by <see cref="DisposeAsync"/>):
/// release every write hold, wait for writes, drain tracked tasks, call the public FlushAsync,
/// and wait for writes again. Each step is bounded at 3 s. Tests make every assertion about
/// stored bytes BEFORE this cleanup runs, so a cleanup flush can never make a test pass.
/// DisposeAsync reports leaks, HTTP sends and unscripted JS calls as a harness failure.</summary>
internal sealed class ProjectLoadHarness : IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly object _gate = new();
    private readonly List<Task> _tasks = [];
    private readonly List<string> _leaks = [];
    private bool _disposed;

    public ProjectLoadHarness()
    {
        Js = new ProjectLoadJsRuntime(new WorkspaceJsRuntime());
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
        if (Workspace.IsOpen || Js.CallCount != 0 || Js.Inner.CallCount != 0)
        {
            throw new WorkspaceHarnessInvariantException(
                "Workspace must start closed with no interop calls.");
        }
    }

    public ProjectLoadJsRuntime Js { get; }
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
    /// scripted picker answer, expecting a CLEAN load (no throw).</summary>
    public async Task OpenByPickAsync(string folder)
    {
        Js.Inner.QueuePick(folder);
        Task open = State.OpenWorkspaceAsync();
        await Track(open).WaitAsync(WorkspaceBounds.Signal);
        Assert.True(Workspace.IsOpen, $"'{folder}' did not open.");
        Assert.Equal(folder, Workspace.Name);
        Assert.Equal(folder, Js.Inner.RootName);
        Assert.Empty(Js.AllUnexpectedCalls);
    }

    /// <summary>Open <paramref name="folder"/> through the public OpenWorkspaceAsync and return
    /// whatever it threw (null for a normal return). Fails only if the open does not FINISH
    /// within the bound; a throw is the workflow's own outcome and is handed back.</summary>
    public async Task<Exception?> OpenByPickCapturingAsync(string folder)
    {
        Js.Inner.QueuePick(folder);
        Task open = State.OpenWorkspaceAsync();
        Track(open);
        Exception? error = null;
        try
        {
            await open.WaitAsync(WorkspaceBounds.Signal);
        }
        catch (Exception ex)
        {
            error = ex;
        }
        Assert.True(open.IsCompleted, $"OpenWorkspaceAsync('{folder}') did not finish within {WorkspaceBounds.Signal}.");
        return error;
    }

    public async Task ReleaseAndSettleAsync()
    {
        Js.Inner.ReleaseAllHolds();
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
        Js.Inner.ReleaseAllHolds();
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
        if (Js.AllUnexpectedCalls is { Count: > 0 } unexpected)
        {
            problems.Add($"unscripted JS call(s): {string.Join("; ", unexpected)}");
        }
        if (Js.Inner.OutstandingWrites != 0)
        {
            problems.Add($"{Js.Inner.OutstandingWrites} fake write(s) still outstanding");
        }
        if (problems.Count > 0)
        {
            throw new WorkspaceHarnessInvariantException(
                "ProjectLoadFailureTests harness invariant(s) violated: " + string.Join(" | ", problems));
        }
    }

    private async Task WaitForWritesAsync(string when)
    {
        try
        {
            await Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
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
