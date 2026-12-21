using TextureStudio.App.Services;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;
using Xunit;

namespace AppWorkflowTests.Fakes;

internal sealed class CloseBoundaryInvariantException(string message)
    : Exception("CloseBoundaryWorkTests harness invariant(s) violated: " + message);

/// <summary>A REAL StudioState and WorkspaceService, wired as Program.cs wires them (same
/// constructor, real ImageCodec / ContentSearchService / Gemini / OpenAI clients /
/// GameCatalog). It is the same arrangement as <see cref="WorkspaceHarness"/>, except that the
/// IJSRuntime is <see cref="CloseBoundaryJsRuntime"/>: the strict in-memory
/// <see cref="WorkspaceJsRuntime"/> plus four scripted codec calls. The HttpClient's only
/// handler is <see cref="WorkspaceRejectingHttpHandler"/>, which counts and refuses every send.
///
/// No key file is ever stored. A test that needs a credential sets the fixture literal through
/// the public <c>ApiKey</c> setter while the workspace is CLOSED, so <c>PersistApiKeyAsync</c>
/// returns before any interop. The loader's key-file reads then get the inner fake's empty
/// (null) answer and leave it in place.
///
/// Cleanup (<see cref="ReleaseAndSettleAsync"/>, run again by <see cref="DisposeAsync"/>), each
/// step bounded at 3 s:
/// <list type="number">
/// <item>Cancel every parked annotation, so no revision reaches its countdown or a provider.</item>
/// <item>Open every write gate and wait for the fake to report no write outstanding.</item>
/// <item>Await every tracked task.</item>
/// <item>Call the public <c>FlushAsync</c>, then wait for writes again.</item>
/// </list>
/// Anything that does not settle, any HTTP send and any unscripted JS call is reported by
/// DisposeAsync.</summary>
internal sealed class CloseBoundaryHarness : IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly object _gate = new();
    private readonly List<Task> _tasks = [];
    private readonly List<string> _leaks = [];
    private bool _disposed;

    public CloseBoundaryHarness()
    {
        Store = new WorkspaceJsRuntime();
        Js = new CloseBoundaryJsRuntime(Store);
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
        if (Workspace.IsOpen || Store.CallCount != 0 || Js.AnnotationCount != 0)
        {
            throw new CloseBoundaryInvariantException("the workspace must start closed with no interop calls.");
        }
    }

    public WorkspaceJsRuntime Store { get; }
    public CloseBoundaryJsRuntime Js { get; }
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
        Track((Task)task);
        return task;
    }

    /// <summary>The public OpenWorkspaceAsync onto a scripted in-memory folder.</summary>
    public async Task OpenByPickAsync(string folder)
    {
        Store.QueuePick(folder);
        await Track(State.OpenWorkspaceAsync()).WaitAsync(WorkspaceBounds.Signal);
        Assert.True(Workspace.IsOpen, $"'{folder}' did not open (banner: {State.Banner}).");
        Assert.False(Workspace.WritesBlocked);
        Assert.Equal(folder, Workspace.Name);
        Assert.Empty(Js.UnexpectedCalls);
    }

    /// <summary>The load's trailing Notify leaves a debounce. FlushAsync cancels it and writes
    /// once, so no clock is involved.</summary>
    public Task SettleAutosaveAsync() =>
        Track(State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);

    public async Task ReleaseAndSettleAsync()
    {
        Js.CancelAllPendingAnnotations();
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
        Js.CancelAllPendingAnnotations();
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
        if (Store.OutstandingWrites != 0)
        {
            problems.Add($"{Store.OutstandingWrites} fake write(s) still outstanding");
        }
        if (problems.Count > 0)
        {
            throw new CloseBoundaryInvariantException(string.Join(" | ", problems));
        }
    }

    private async Task WaitForWritesAsync(string when)
    {
        try
        {
            await Store.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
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
