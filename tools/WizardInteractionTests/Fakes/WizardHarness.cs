using AngleSharp.Dom;
using AppWorkflowTests.Fakes;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using TextureStudio.App.Pages;
using TextureStudio.App.Services;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;
using Xunit;

namespace WizardInteractionTests.Fakes;

internal sealed class WizardHarnessInvariantException(string message) : Exception(message);

/// <summary>A REAL StudioState and REAL WorkspaceService wired the way Program.cs wires them
/// (same constructor; real ImageCodec / ContentSearchService / Gemini / OpenAI clients /
/// GameCatalog), the REAL WorkspaceWizard component rendered by bUnit, and two fakes:
/// <list type="bullet">
/// <item><see cref="WizardJsRuntime"/> (wrapping the linked strict in-memory
/// <see cref="WorkspaceJsRuntime"/>) is the only IJSRuntime: services and components alike.</item>
/// <item>The linked <see cref="WorkspaceRejectingHttpHandler"/> is the only HTTP handler.</item>
/// </list>
/// No credential is set. Key-file reads get the inner fake's empty answer.
///
/// Cleanup (<see cref="ReleaseAndSettleAsync"/>, run again by <see cref="DisposeAsync"/>), each
/// step bounded at 3 s:
/// <list type="number">
/// <item>Answer every parked pick with null (dismissed dialog); open every write gate.</item>
/// <item>Wait for the inner fake to report no write outstanding.</item>
/// <item>Await every tracked task (clicks, opens).</item>
/// <item>Public <c>FlushAsync</c>: cancels/awaits any debounce; writes in memory only if open.</item>
/// <item>Open gates and wait for writes again; dispose the bUnit context.</item>
/// </list>
/// Leaks, HTTP sends, unscripted interop (wrapper or inner) and outstanding writes are reported
/// by DisposeAsync, never from a test's own flow.</summary>
internal sealed class WizardHarness : IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly object _gate = new();
    private readonly List<Task> _tasks = [];
    private readonly List<string> _leaks = [];
    private int _finished;
    private bool _disposed;

    public WizardHarness(string hostOs = "MacOs")
    {
        Inner = new WorkspaceJsRuntime();
        Js = new WizardJsRuntime(Inner, hostOs);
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

        Ctx = new Bunit.TestContext();
        Ctx.Services.AddSingleton(State);
        // Registered after bUnit's own IJSRuntime, so it is the one every component resolves.
        Ctx.Services.AddSingleton<IJSRuntime>(Js);

        if (Workspace.IsOpen || Js.CallCount != 0 || Inner.CallCount != 0)
        {
            throw new WizardHarnessInvariantException(
                "Workspace must start closed with no interop calls.");
        }
    }

    public WorkspaceJsRuntime Inner { get; }
    public WizardJsRuntime Js { get; }
    public WorkspaceRejectingHttpHandler Http { get; }
    public WorkspaceService Workspace { get; }
    public StudioState State { get; }
    public Bunit.TestContext Ctx { get; }

    /// <summary>How many times the wizard raised OnFinished.</summary>
    public int Finished => Volatile.Read(ref _finished);

    public IRenderedComponent<WorkspaceWizard> Render() =>
        Ctx.RenderComponent<WorkspaceWizard>(ps => ps
            .Add(p => p.OnFinished, () => { Interlocked.Increment(ref _finished); }));

    public Task Track(Task task)
    {
        lock (_gate)
        {
            _tasks.Add(task);
        }
        return task;
    }

    /// <summary>A real DOM click through bUnit's event dispatch. The returned task completes
    /// when the component's handler (and its follow-up render) has completed.</summary>
    public Task Click(IElement element) => Track(element.ClickAsync(new MouseEventArgs()));

    /// <summary>Runs an empty work item on the renderer's dispatcher. The dispatcher is
    /// serial, so when this completes every work item queued before it (a click's synchronous
    /// part and the render that follows it) has finished. No clock.</summary>
    public static Task DispatcherBarrier(IRenderedComponent<WorkspaceWizard> cut) =>
        cut.InvokeAsync(() => { }).WaitAsync(WorkspaceBounds.Signal);

    /// <summary>Open <paramref name="folder"/> through the public OpenWorkspaceAsync with a
    /// scripted picker answer (setup, not under test), then settle the load's debounce with the
    /// public FlushAsync. Afterwards no debounce is pending.</summary>
    public async Task OpenAndSettleAsync(string folder, IReadOnlyDictionary<string, byte[]> files)
    {
        Inner.AddFolder(folder, files);
        Inner.QueuePick(folder);
        await Track(State.OpenWorkspaceAsync()).WaitAsync(WorkspaceBounds.Signal);
        Assert.True(Workspace.IsOpen, $"'{folder}' did not open.");
        Assert.Equal(folder, Workspace.Name);
        Assert.Equal(folder, Inner.RootName);
        await Track(State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);
        Assert.Empty(Inner.UnexpectedCalls);
        Assert.Empty(Js.UnexpectedCalls);
    }

    public Task SettleAutosaveAsync() =>
        Track(State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);

    public async Task ReleaseAndSettleAsync()
    {
        Js.CancelAllPickHolds();
        Inner.ReleaseAllHolds();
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
        Js.CancelAllPickHolds();
        Inner.ReleaseAllHolds();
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
        try
        {
            Ctx.Dispose();
        }
        catch (Exception ex)
        {
            AddLeak($"bUnit context dispose threw {ex.GetType().Name}: {ex.Message}");
        }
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
        if (Js.UnexpectedCalls is { Count: > 0 } wrapper)
        {
            problems.Add($"unscripted JS call(s) at the wizard runtime: {string.Join("; ", wrapper)}");
        }
        if (Inner.UnexpectedCalls is { Count: > 0 } inner)
        {
            problems.Add($"unscripted workspace JS call(s): {string.Join("; ", inner)}");
        }
        if (Inner.OutstandingWrites != 0)
        {
            problems.Add($"{Inner.OutstandingWrites} fake write(s) still outstanding");
        }
        if (problems.Count > 0)
        {
            throw new WizardHarnessInvariantException(
                "WizardInteractionTests harness invariant(s) violated: " + string.Join(" | ", problems));
        }
    }

    private async Task WaitForWritesAsync(string when)
    {
        try
        {
            await Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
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
