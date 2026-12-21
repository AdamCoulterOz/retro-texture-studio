using AppWorkflowTests.Fakes;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace WizardInteractionTests.Fakes;

/// <summary>Thrown for every interop call <see cref="WizardJsRuntime"/> neither answers nor
/// delegates. The call is also recorded, so a production <c>catch</c> that swallows the throw
/// still shows up in <see cref="WizardJsRuntime.UnexpectedCalls"/>.</summary>
internal sealed class UnexpectedWizardJsCallException(string detail)
    : Exception($"WizardInteractionTests: unscripted JS interop call: {detail}. Only hostOs, " +
                "InputFile init and the workspace identifiers mirrored by WorkspaceJsRuntime are answered.");

/// <summary>A test-owned gate for ONE <c>studioInterop.pickWorkspace</c> call.
/// <see cref="Started"/> completes (with the call's 1-based pick sequence) the moment
/// production issues the call. Nothing reaches the inner <see cref="WorkspaceJsRuntime"/> until
/// the test chooses:
/// <list type="bullet">
/// <item><see cref="Release"/>: the call goes to the inner runtime, which answers from its
/// scripted queue. The test must <c>QueuePick</c> first.</item>
/// <item><see cref="Cancel"/>: the call is answered with null without touching the inner
/// runtime. That is what interop.js returns when the user dismisses the dialog, and root
/// stays where it was in both.</item>
/// </list>
/// Continuations run asynchronously.</summary>
internal sealed class WizardPickHold
{
    private readonly TaskCompletionSource<int> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<int> Started => _started.Task;
    /// <summary>Completes once the held call has produced its answer (or been disarmed).</summary>
    public Task Settled => _settled.Task;
    public bool IsClaimed => _started.Task.IsCompletedSuccessfully;

    public void Release() => _gate.TrySetResult(true);
    public void Cancel() => _gate.TrySetResult(false);

    internal Task<bool> Gate => _gate.Task;
    internal void MarkStarted(int sequence) => _started.TrySetResult(sequence);
    internal void MarkSettled() => _settled.TrySetResult();

    /// <summary>Cleanup for a hold no call ever claimed.</summary>
    internal void Disarm()
    {
        _started.TrySetCanceled();
        _gate.TrySetResult(false);
        _settled.TrySetResult();
    }
}

/// <summary>The ONE <see cref="IJSRuntime"/> this harness registers: the wizard's
/// <c>@inject IJSRuntime</c>, InputFile's injected runtime, and the runtime handed to
/// WorkspaceService / ImageCodec / ContentSearchService all resolve to this instance.
///
/// It answers exactly two calls itself:
/// <list type="bullet">
/// <item><c>studioInterop.hostOs</c> (string, no args): the configured OS name.
/// WorkspaceWizard.razor:571 is its only caller.</item>
/// <item><c>Blazor._internal.InputFile.init</c> (void, exactly one ElementReference and one
/// DotNetObjectReference, in either order): recorded, nothing else. This is the framework's
/// own call from <c>InputFile.OnAfterRenderAsync</c>; it is only reached when a test renders
/// the Data step. The identifier and shape are from public ASP.NET Core knowledge, not read
/// from the shared framework here (see README).</item>
/// </list>
/// It delegates exactly the seven workspace identifiers <see cref="WorkspaceJsRuntime"/>
/// mirrors, unchanged, to an inner instance (which keeps its own strict shape checks and its
/// own refusal record). <c>pickWorkspace</c> can additionally be parked by a
/// <see cref="WizardPickHold"/>. EVERY other identifier, result type or argument shape is
/// recorded here and refused by throwing. There are no defaults for unknown calls.</summary>
internal sealed class WizardJsRuntime(WorkspaceJsRuntime inner, string hostOs) : IJSRuntime
{
    public const string HostOs = "studioInterop.hostOs";
    public const string InputFileInit = "Blazor._internal.InputFile.init";

    private static readonly HashSet<string> Delegated = new(StringComparer.Ordinal)
    {
        WorkspaceJsRuntime.PickWorkspace,
        WorkspaceJsRuntime.WsRecents,
        WorkspaceJsRuntime.WsOpenRecent,
        WorkspaceJsRuntime.WsProbeWrite,
        WorkspaceJsRuntime.WsWrite,
        WorkspaceJsRuntime.WsRead,
        WorkspaceJsRuntime.WsList,
    };

    private readonly object _gate = new();
    private readonly List<string> _calls = [];
    private readonly List<string> _unexpected = [];
    private readonly Queue<WizardPickHold> _armedPicks = new();
    private readonly List<WizardPickHold> _allPicks = [];
    private int _pickCalls;
    private int _hostOsCalls;
    private int _inputFileInits;

    public WorkspaceJsRuntime Inner { get; } = inner;

    // ---- Test-side setup ----

    /// <summary>Park the next <c>pickWorkspace</c> call that has no earlier hold waiting.
    /// Holds are claimed in arming order.</summary>
    public WizardPickHold HoldNextPick()
    {
        var hold = new WizardPickHold();
        lock (_gate)
        {
            _armedPicks.Enqueue(hold);
            _allPicks.Add(hold);
        }
        return hold;
    }

    /// <summary>Cleanup: disarm unclaimed holds and answer every still-parked pick with null
    /// (a dismissed dialog), never with a folder.</summary>
    public void CancelAllPickHolds()
    {
        WizardPickHold[] armed;
        WizardPickHold[] all;
        lock (_gate)
        {
            armed = _armedPicks.ToArray();
            _armedPicks.Clear();
            all = _allPicks.ToArray();
        }
        foreach (var hold in armed)
        {
            hold.Disarm();
        }
        foreach (var hold in all)
        {
            hold.Cancel();
        }
    }

    // ---- Test-side observation ----

    /// <summary>Every identifier this runtime was asked for, in order, answered, delegated or
    /// refused.</summary>
    public IReadOnlyList<string> Calls
    {
        get { lock (_gate) { return _calls.ToArray(); } }
    }

    public int CallCount
    {
        get { lock (_gate) { return _calls.Count; } }
    }

    public int PickCalls => Volatile.Read(ref _pickCalls);
    public int HostOsCalls => Volatile.Read(ref _hostOsCalls);
    public int InputFileInits => Volatile.Read(ref _inputFileInits);

    public IReadOnlyList<string> UnexpectedCalls
    {
        get { lock (_gate) { return _unexpected.ToArray(); } }
    }

    // ---- IJSRuntime ----

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        Dispatch<TValue>(identifier, args);

    public ValueTask<TValue> InvokeAsync<TValue>(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        Dispatch<TValue>(identifier, args);

    // Defensive, matching the existing AppWorkflowTests fakes: if the referenced IJSRuntime
    // declares these members, any call is refused and recorded. If it does not, they are inert
    // extra methods. Nothing under test calls them.
    public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args) =>
        throw Refuse("new " + identifier, typeof(IJSObjectReference), args?.Length ?? 0);

    public ValueTask<IJSObjectReference> InvokeConstructorAsync(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        throw Refuse("new " + identifier, typeof(IJSObjectReference), args?.Length ?? 0);

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier) =>
        throw Refuse("get " + identifier, typeof(TValue), 0);

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier, CancellationToken cancellationToken) =>
        throw Refuse("get " + identifier, typeof(TValue), 0);

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value) =>
        throw Refuse("set " + identifier, typeof(TValue), 1);

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value, CancellationToken cancellationToken) =>
        throw Refuse("set " + identifier, typeof(TValue), 1);

    private ValueTask<TValue> Dispatch<TValue>(string identifier, object?[]? args)
    {
        args ??= [];
        var type = typeof(TValue);

        if (identifier == HostOs && type == typeof(string) && args.Length == 0)
        {
            Record(identifier);
            Interlocked.Increment(ref _hostOsCalls);
            return new ValueTask<TValue>((TValue)(object)hostOs);
        }

        if (identifier == InputFileInit && type == typeof(IJSVoidResult) && IsInputFileInitShape(args))
        {
            Record(identifier);
            Interlocked.Increment(ref _inputFileInits);
            return new ValueTask<TValue>(default(TValue)!);
        }

        if (identifier == WorkspaceJsRuntime.PickWorkspace && type == typeof(string) && args.Length == 0)
        {
            WizardPickHold? hold;
            int sequence;
            lock (_gate)
            {
                _calls.Add(identifier);
                sequence = ++_pickCalls;
                hold = _armedPicks.Count > 0 ? _armedPicks.Dequeue() : null;
            }
            if (hold is null)
            {
                return Inner.InvokeAsync<TValue>(identifier, args);
            }
            hold.MarkStarted(sequence);
            return AwaitHeldPickAsync<TValue>(hold, identifier, args);
        }

        if (Delegated.Contains(identifier))
        {
            // Shape is the inner runtime's business: a wrong shape is refused AND recorded there.
            Record(identifier);
            return Inner.InvokeAsync<TValue>(identifier, args);
        }

        throw Refuse(identifier, type, args.Length);
    }

    private async ValueTask<TValue> AwaitHeldPickAsync<TValue>(
        WizardPickHold hold, string identifier, object?[] args)
    {
        try
        {
            var passToInner = await hold.Gate.ConfigureAwait(false);
            if (!passToInner)
            {
                return default!; // null: the dialog was dismissed (interop.js 324-333)
            }
            return await Inner.InvokeAsync<TValue>(identifier, args).ConfigureAwait(false);
        }
        finally
        {
            hold.MarkSettled();
        }
    }

    /// <summary>Exactly two arguments: one <see cref="ElementReference"/> and one
    /// <c>DotNetObjectReference&lt;T&gt;</c>, in either order.</summary>
    private static bool IsInputFileInitShape(object?[] args) =>
        args.Length == 2 &&
        args.Count(a => a is ElementReference) == 1 &&
        args.Count(a => a is not null && a.GetType().IsGenericType &&
                        a.GetType().GetGenericTypeDefinition() == typeof(DotNetObjectReference<>)) == 1;

    private void Record(string identifier)
    {
        lock (_gate)
        {
            _calls.Add(identifier);
        }
    }

    private UnexpectedWizardJsCallException Refuse(string identifier, Type resultType, int argCount)
    {
        var detail = $"{identifier} -> {resultType.Name} ({argCount} arg(s))";
        lock (_gate)
        {
            _calls.Add(identifier);
            _unexpected.Add(detail);
        }
        return new UnexpectedWizardJsCallException(detail);
    }
}
