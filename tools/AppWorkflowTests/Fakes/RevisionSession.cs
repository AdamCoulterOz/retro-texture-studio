using TextureStudio.App.Services;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;

namespace AppWorkflowTests.Fakes;

/// <summary>A harness-invariant breach found while cleaning up a revision session.</summary>
internal sealed class RevisionInvariantException(string message)
    : Exception("AppWorkflowTests (revision) invariant(s) violated: " + message);

/// <summary>Upper bounds on every await in the revision tests. Failure guards only: a bound
/// elapsing fails the test with a TimeoutException; no passing path waits on a clock except
/// production's own 5 x 1 s arming countdown inside ReviseJobAsync, which the tests cannot
/// shorten without editing production.</summary>
internal static class RevisionWaits
{
    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(20);
}

/// <summary>One "browser session": a REAL StudioState wired as Program.cs wires it (same
/// constructor; real ImageCodec, WorkspaceService, ContentSearchService, GeminiImageClient,
/// OpenAiImageClient, GameCatalog), except that the IJSRuntime is
/// <see cref="RevisionJsRuntime"/> over a shared <see cref="RevisionFakeStore"/> and the single
/// HttpClient's only handler is <see cref="RevisionGeminiHandler"/>.
///
/// Two sessions over one store model close-the-app-and-come-back: the second StudioState has
/// no memory of the first and sees only what was persisted in the store.
///
/// Cleanup (<see cref="DisposeAsync"/>): unsubscribe signals; cancel tracked jobs through the
/// public CancelJob; await every tracked task within the bound; if the workspace is still open,
/// CloseWorkspaceAsync, which flushes (cancelling the pending debounced auto-save and awaiting
/// any save in flight) and cancels queued/running jobs; dispose the HttpClient; then report
/// leaks, refused HTTP and unscripted JS as a <see cref="RevisionInvariantException"/>.</summary>
internal sealed class RevisionSession : IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly object _gate = new();
    private readonly List<Task> _tasks = [];
    private readonly List<GenerationJob> _jobs = [];
    private readonly List<(TaskCompletionSource<int> Signal, Action Handler)> _signals = [];
    private bool _disposed;

    public RevisionSession(RevisionFakeStore store)
    {
        Store = store;
        Js = new RevisionJsRuntime(store);
        Gemini = new RevisionGeminiHandler();
        _client = new HttpClient(Gemini, disposeHandler: true);
        Workspace = new WorkspaceService(Js);
        State = new StudioState(
            new ImageCodec(Js),
            new GeminiImageClient(_client),
            new OpenAiImageClient(_client),
            Workspace,
            new ContentSearchService(Js),
            new GameCatalog(),
            _client);
        if (Workspace.IsOpen || Js.Calls.Count != 0)
        {
            throw new RevisionInvariantException("a new session must start closed and silent.");
        }
    }

    public RevisionFakeStore Store { get; }
    public RevisionJsRuntime Js { get; }
    public RevisionGeminiHandler Gemini { get; }
    public WorkspaceService Workspace { get; }
    public StudioState State { get; }

    /// <summary>The public Open workspace path: pickWorkspace → wsProbeWrite → load
    /// project.json, source/ listing, both key files, chatgpt-plan.json, redraws/ listing.</summary>
    public async Task OpenAsync()
    {
        await State.OpenWorkspaceAsync().WaitAsync(RevisionWaits.Bound);
        if (!Workspace.IsOpen || Workspace.Name != RevisionFakeStore.RootName || Workspace.WritesBlocked)
        {
            throw new RevisionInvariantException(
                $"workspace did not open writable on '{RevisionFakeStore.RootName}' (banner: {State.Banner}).");
        }
    }

    public Task Track(Task task)
    {
        lock (_gate)
        {
            _tasks.Add(task);
        }
        return task;
    }

    public GenerationJob Track(GenerationJob job)
    {
        lock (_gate)
        {
            _jobs.Add(job);
        }
        return job;
    }

    /// <summary>Completes (with the countdown seen) the first time OnChange fires while
    /// <paramref name="job"/> is Queued with a positive Countdown — ArmCountdownAsync has
    /// published a second. Subscribe BEFORE starting the revision.</summary>
    public Task<int> ArmedSignal(GenerationJob job)
    {
        var signal = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action handler = () =>
        {
            if (job.State == JobState.Queued && job.Countdown > 0)
            {
                signal.TrySetResult(job.Countdown);
            }
        };
        lock (_gate)
        {
            _signals.Add((signal, handler));
        }
        State.OnChange += handler;
        return signal.Task;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        var problems = new List<string>();

        (TaskCompletionSource<int> Signal, Action Handler)[] signals;
        GenerationJob[] jobs;
        Task[] tasks;
        lock (_gate)
        {
            signals = _signals.ToArray();
            jobs = _jobs.ToArray();
            tasks = _tasks.ToArray();
        }
        foreach (var (signal, handler) in signals)
        {
            State.OnChange -= handler;
            signal.TrySetCanceled();
        }
        foreach (var job in jobs)
        {
            State.CancelJob(job); // Queued/Running only; Ready jobs are untouched
        }
        for (var i = 0; i < tasks.Length; i++)
        {
            try
            {
                await tasks[i].WaitAsync(RevisionWaits.Bound);
            }
            catch
            {
                // The workflow's own outcome; each test asserts what it needs before cleanup.
            }
            if (!tasks[i].IsCompleted)
            {
                problems.Add($"tracked task #{i} did not settle within {RevisionWaits.Bound}");
            }
        }
        if (Workspace.IsOpen)
        {
            try
            {
                await State.CloseWorkspaceAsync().WaitAsync(RevisionWaits.Bound);
            }
            catch (Exception ex)
            {
                problems.Add($"CloseWorkspaceAsync during cleanup failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
        _client.Dispose();

        if (Gemini.Refused is { Count: > 0 } refused)
        {
            problems.Add($"refused HTTP request(s): {string.Join("; ", refused)}");
        }
        if (Js.UnexpectedCalls is { Count: > 0 } unexpected)
        {
            problems.Add($"unscripted JS call(s): {string.Join("; ", unexpected)}");
        }
        if (Workspace.IsOpen)
        {
            problems.Add("workspace still open after cleanup");
        }
        if (problems.Count > 0)
        {
            throw new RevisionInvariantException(string.Join(" | ", problems));
        }
    }
}
