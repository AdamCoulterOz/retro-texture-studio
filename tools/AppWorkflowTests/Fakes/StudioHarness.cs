using TextureStudio.App.Services;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;
using Xunit;

namespace AppWorkflowTests.Fakes;

internal sealed class HarnessInvariantException(string message) : Exception(message);

/// <summary>A REAL StudioState wired exactly as Program.cs wires it (same constructor, same
/// real ImageCodec / WorkspaceService / ContentSearchService / Gemini / OpenAI clients /
/// GameCatalog), except that the IJSRuntime is <see cref="ScriptedJsRuntime"/> and the
/// HttpClient's handler is <see cref="ForbiddenHttpHandler"/>.
///
/// The workspace starts CLOSED and nothing can open it (every picker/restore interop call is
/// refused), so StudioState's key setters, auto-save and flush all take their
/// "!workspace.IsOpen → return" branches: nothing is persisted anywhere.
///
/// Every task and job a test hands to <see cref="Track(Task)"/>/<see cref="Track(GenerationJob)"/>
/// is cancelled, released and drained by <see cref="ReleaseAndDrainAsync"/> (each test's
/// finally) and again by <see cref="DisposeAsync"/>, which then enforces the global
/// invariants: zero HTTP sends, zero unscripted JS calls, workspace still closed, nothing left
/// running.</summary>
internal sealed class StudioHarness : IAsyncDisposable
{
    /// <summary>Not a credential. Only ever assigned to StudioState.ApiKey while the workspace
    /// is closed; HasProviderCredential needs a non-blank value to let ReviseJobAsync proceed.</summary>
    public const string DummyGeminiKey = "appworkflowtests-dummy-not-a-credential";

    private readonly HttpClient _client;
    private readonly object _gate = new();
    private readonly List<Task> _tasks = [];
    private readonly List<GenerationJob> _jobs = [];
    private readonly List<(TaskCompletionSource<int> Signal, Action Handler)> _signals = [];
    private readonly List<string> _leaks = [];
    private bool _disposed;

    public StudioHarness()
    {
        Js = new ScriptedJsRuntime();
        Http = new ForbiddenHttpHandler();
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
        if (Workspace.IsOpen)
        {
            throw new HarnessInvariantException("Workspace must start closed.");
        }
    }

    public ScriptedJsRuntime Js { get; }
    public ForbiddenHttpHandler Http { get; }
    public WorkspaceService Workspace { get; }
    public StudioState State { get; }

    /// <summary>Give StudioState a non-blank Gemini key through its public setter. The
    /// workspace is asserted closed before and after, which is what makes the setter's
    /// persistence a no-op (StudioState.PersistApiKeyAsync returns on !workspace.IsOpen).</summary>
    public void UseDummyGeminiKey()
    {
        Assert.False(Workspace.IsOpen, "Dummy key may only be assigned with the workspace closed.");
        State.ApiKey = DummyGeminiKey;
        Assert.False(Workspace.IsOpen);
        Assert.Equal(0, Js.CallCount);
    }

    public GenerationJob Track(GenerationJob job)
    {
        lock (_gate)
        {
            _jobs.Add(job);
        }
        return job;
    }

    public Task Track(Task task)
    {
        lock (_gate)
        {
            _tasks.Add(task);
        }
        return task;
    }

    /// <summary>A signal that completes (with the countdown value seen) the first time
    /// StudioState raises OnChange while <paramref name="job"/> is Queued with a positive
    /// Countdown — i.e. ReviseJobAsync has passed its annotation await, set Queued, and
    /// ArmCountdownAsync has published its first second. Purely event-driven; subscribe BEFORE
    /// releasing the annotation. Cleanup unsubscribes and cancels it.</summary>
    public Task<int> RevisionArmedSignal(GenerationJob job)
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

    /// <summary>Leave nothing running. Order matters:
    /// 1. cancel every tracked job through the public CancelJob (Queued/Running only) and its
    ///    public Cts, so anything already in a countdown stops immediately;
    /// 2. CANCEL (never complete) every pending annotation, so no parked ReviseJobAsync can
    ///    proceed to re-arm a fresh token source and start a countdown;
    /// 3. cancel again, then await every tracked task within <see cref="HarnessBounds.Settle"/>,
    ///    swallowing the workflow's own outcome (tests assert what they need first);
    /// 4. record any task that did not settle as a leak (thrown by DisposeAsync, not here, so a
    ///    red assertion is never masked by cleanup).</summary>
    public async Task ReleaseAndDrainAsync()
    {
        (TaskCompletionSource<int> Signal, Action Handler)[] signals;
        lock (_gate)
        {
            signals = _signals.ToArray();
            _signals.Clear();
        }
        foreach (var (signal, handler) in signals)
        {
            State.OnChange -= handler;
            signal.TrySetCanceled();
        }

        CancelEveryTrackedJob();
        Js.CancelAllPendingAnnotations();
        CancelEveryTrackedJob();

        Task[] tasks;
        lock (_gate)
        {
            tasks = _tasks.ToArray();
        }
        for (var i = 0; i < tasks.Length; i++)
        {
            try
            {
                await tasks[i].WaitAsync(HarnessBounds.Settle);
            }
            catch
            {
                // The released/cancelled workflow's own outcome (e.g. today's TaskCanceledException
                // escaping ReviseJobAsync from its annotation await). Not asserted here.
            }
            if (!tasks[i].IsCompleted)
            {
                lock (_gate)
                {
                    _leaks.Add($"tracked task #{i} did not settle within {HarnessBounds.Settle}");
                }
            }
        }
        CancelEveryTrackedJob();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        await ReleaseAndDrainAsync();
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
        if (Workspace.IsOpen)
        {
            problems.Add("workspace was opened");
        }
        if (problems.Count > 0)
        {
            throw new HarnessInvariantException(
                "AppWorkflowTests harness invariant(s) violated: " + string.Join(" | ", problems));
        }
    }

    private void CancelEveryTrackedJob()
    {
        GenerationJob[] jobs;
        lock (_gate)
        {
            jobs = _jobs.ToArray();
        }
        foreach (var job in jobs)
        {
            State.CancelJob(job);
            try
            {
                job.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Nothing in the code under test disposes job token sources; tolerated anyway.
            }
        }
    }
}
