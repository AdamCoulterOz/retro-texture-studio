using TextureStudio.App.Services;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;
using Xunit;

namespace AppWorkflowTests.Fakes;

/// <summary>A REAL StudioState and a REAL WorkspaceService, built with the same constructor
/// call as <see cref="WorkspaceHarness"/>. The only difference is the IJSRuntime: here it is
/// <see cref="WorkspaceOpenJsRuntime"/>, which wraps a fresh strict
/// <see cref="WorkspaceJsRuntime"/>. The HttpClient's only handler is
/// <see cref="WorkspaceRejectingHttpHandler"/>.
///
/// Cleanup (<see cref="ReleaseAndSettleAsync"/>, run again by <see cref="DisposeAsync"/>)
/// releases every picker gate and every write hold, waits for writes, drains tracked tasks,
/// calls the public FlushAsync, and waits for writes again. Each step is bounded at 3 s.
/// DisposeAsync then reports leaks, HTTP sends, and unscripted JS calls (from the wrapper or
/// the inner fake) as a harness failure.</summary>
internal sealed class WorkspaceOpenHarness : IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly object _gate = new();
    private readonly List<Task> _tasks = [];
    private readonly List<string> _leaks = [];
    private bool _disposed;

    public WorkspaceOpenHarness()
    {
        Js = new WorkspaceOpenJsRuntime(new WorkspaceJsRuntime());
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

    public WorkspaceOpenJsRuntime Js { get; }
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

    public Task<T> Track<T>(Task<T> task)
    {
        lock (_gate)
        {
            _tasks.Add(task);
        }
        return task;
    }

    /// <summary>Open <paramref name="folder"/> through the public OpenWorkspaceAsync with a
    /// scripted, ungated picker answer. Awaited as a plain Task, so this still compiles if
    /// OpenWorkspaceAsync later returns Task&lt;bool&gt;.</summary>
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

    public Task SettleAutosaveAsync() =>
        Track(State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);

    public async Task ReleaseAndSettleAsync()
    {
        Js.ReleaseAllGates();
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
        Js.ReleaseAllGates();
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
        if (Js.UnansweredPickers != 0)
        {
            problems.Add($"{Js.UnansweredPickers} held picker(s) never released");
        }
        if (Js.Inner.OutstandingWrites != 0)
        {
            problems.Add($"{Js.Inner.OutstandingWrites} fake write(s) still outstanding");
        }
        if (problems.Count > 0)
        {
            throw new WorkspaceHarnessInvariantException(
                "WorkspaceOpenGuardTests harness invariant(s) violated: " + string.Join(" | ", problems));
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
