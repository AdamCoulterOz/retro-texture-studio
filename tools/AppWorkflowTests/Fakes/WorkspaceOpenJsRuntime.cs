using Microsoft.JSInterop;

namespace AppWorkflowTests.Fakes;

/// <summary>Thrown for a call <see cref="WorkspaceOpenJsRuntime"/> itself answers but has no
/// script for (for example <c>restoreWorkspace</c> with no queued answer). It is recorded in
/// <see cref="WorkspaceOpenJsRuntime.UnexpectedCalls"/> as well, so a production <c>catch</c>
/// that swallows it still shows up.</summary>
internal sealed class UnexpectedWorkspaceOpenJsCallException(string detail)
    : Exception($"WorkspaceOpenGuardTests: unscripted JS interop call: {detail}.");

/// <summary>A test-owned gate for the NEXT <c>pickWorkspace</c>. It models a folder picker the
/// user has not answered yet. <see cref="Started"/> completes when production calls the
/// picker. Until <see cref="Release"/>, the call has not reached the inner fake, so the inner
/// fake's picker queue is untouched and its root has not moved.</summary>
internal sealed class WorkspaceOpenGate
{
    private readonly TaskCompletionSource _started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _gate =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Started => _started.Task;
    public bool HasStarted => _started.Task.IsCompletedSuccessfully;
    public bool IsReleased => _gate.Task.IsCompleted;

    public void Release() => _gate.TrySetResult();

    internal Task Gate => _gate.Task;
    internal void MarkStarted() => _started.TrySetResult();

    /// <summary>Cleanup for a gate that no call ever claimed.</summary>
    internal void Disarm()
    {
        _started.TrySetCanceled();
        _gate.TrySetResult();
    }
}

/// <summary>A thin wrapper over the existing strict <see cref="WorkspaceJsRuntime"/>. It
/// changes only these calls:
/// <list type="bullet">
/// <item><c>pickWorkspace</c>: it can be HELD (<see cref="HoldNextPick"/>) until the test
/// releases it. It is forwarded to the inner fake only on release. While a held picker is
/// unanswered, a further <c>pickWorkspace</c> is rejected with a <see cref="JSException"/>.
/// That models the browser's "File picker already active" rejection. The rejected call is
/// counted, not treated as unscripted.</item>
/// <item><c>restoreWorkspace(interactive)</c> (which the inner fake does not mirror): it is
/// answered only from <see cref="QueueRestoreRefusal"/> with null, meaning "permission not
/// granted". The call leaves the root where it was. With no script it is recorded and
/// refused.</item>
/// <item><c>wsProbeWrite</c>: if a scripted answer is queued (<see cref="QueueProbeAnswer"/>),
/// that answer is returned. Otherwise the call is forwarded.</item>
/// </list>
/// Every other call, including every unknown identifier, is forwarded unchanged to the inner
/// strict fake. The inner fake records it and refuses it by throwing. Every call through
/// this wrapper is recorded in <see cref="Calls"/>, so the tests can count "no JS at all" as
/// well as "no picker/permission JS".</summary>
internal sealed class WorkspaceOpenJsRuntime(WorkspaceJsRuntime inner) : IJSRuntime
{
    public const string RestoreWorkspace = "studioInterop.restoreWorkspace";

    private readonly object _gate = new();
    private readonly List<string> _calls = [];
    private readonly List<string> _unexpected = [];
    private readonly Queue<WorkspaceOpenGate> _armedPickGates = new();
    private readonly List<WorkspaceOpenGate> _allPickGates = [];
    private readonly Queue<bool> _probeAnswers = new();
    private int _restoreRefusals;
    private int _rejectedConcurrentPicks;

    public WorkspaceJsRuntime Inner => inner;

    // ---- Test-side setup ----

    /// <summary>Hold the next <c>pickWorkspace</c> until the gate is released.</summary>
    public WorkspaceOpenGate HoldNextPick()
    {
        var gate = new WorkspaceOpenGate();
        lock (_gate)
        {
            _armedPickGates.Enqueue(gate);
            _allPickGates.Add(gate);
        }
        return gate;
    }

    /// <summary>The next <c>restoreWorkspace</c> answers null: permission was not granted,
    /// or nothing is remembered.</summary>
    public void QueueRestoreRefusal()
    {
        lock (_gate)
        {
            _restoreRefusals++;
        }
    }

    /// <summary>The next <c>wsProbeWrite</c> answers <paramref name="writable"/> without
    /// touching the inner store.</summary>
    public void QueueProbeAnswer(bool writable)
    {
        lock (_gate)
        {
            _probeAnswers.Enqueue(writable);
        }
    }

    /// <summary>Cleanup: disarm every unclaimed gate and release every claimed one. A
    /// released picker then forwards to the inner fake, which answers from its queue (or
    /// refuses and records the call if nothing is queued).</summary>
    public void ReleaseAllGates()
    {
        WorkspaceOpenGate[] armed;
        WorkspaceOpenGate[] all;
        lock (_gate)
        {
            armed = _armedPickGates.ToArray();
            _armedPickGates.Clear();
            all = _allPickGates.ToArray();
        }
        foreach (var gate in armed)
        {
            gate.Disarm();
        }
        foreach (var gate in all)
        {
            gate.Release();
        }
    }

    // ---- Test-side observation ----

    /// <summary>Every call that reached this wrapper, in order, including forwarded ones.</summary>
    public IReadOnlyList<string> Calls
    {
        get { lock (_gate) { return _calls.ToArray(); } }
    }

    public int CallCount
    {
        get { lock (_gate) { return _calls.Count; } }
    }

    public int CountOf(string identifier)
    {
        lock (_gate)
        {
            return _calls.Count(c => c == identifier);
        }
    }

    /// <summary>Pickers rejected because a held picker was still unanswered.</summary>
    public int RejectedConcurrentPicks
    {
        get { lock (_gate) { return _rejectedConcurrentPicks; } }
    }

    /// <summary>Held pickers that have started and not been released.</summary>
    public int UnansweredPickers
    {
        get { lock (_gate) { return _allPickGates.Count(g => g.HasStarted && !g.IsReleased); } }
    }

    /// <summary>Calls this wrapper itself refused.</summary>
    public IReadOnlyList<string> UnexpectedCalls
    {
        get { lock (_gate) { return _unexpected.ToArray(); } }
    }

    /// <summary>This wrapper's refusals plus the inner strict fake's refusals.</summary>
    public IReadOnlyList<string> AllUnexpectedCalls => [.. UnexpectedCalls, .. inner.UnexpectedCalls];

    // ---- IJSRuntime ----

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        Dispatch<TValue>(identifier, args);

    public ValueTask<TValue> InvokeAsync<TValue>(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        Dispatch<TValue>(identifier, args);

    // Forwarded to the inner fake, which refuses and records them. The signatures match
    // WorkspaceJsRuntime's exactly, so this compiles whether or not IJSRuntime declares them.
    public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args)
    {
        Record("new " + identifier);
        return inner.InvokeConstructorAsync(identifier, args);
    }

    public ValueTask<IJSObjectReference> InvokeConstructorAsync(
        string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        Record("new " + identifier);
        return inner.InvokeConstructorAsync(identifier, cancellationToken, args);
    }

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier)
    {
        Record("get " + identifier);
        return inner.GetValueAsync<TValue>(identifier);
    }

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier, CancellationToken cancellationToken)
    {
        Record("get " + identifier);
        return inner.GetValueAsync<TValue>(identifier, cancellationToken);
    }

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value)
    {
        Record("set " + identifier);
        return inner.SetValueAsync(identifier, value);
    }

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value, CancellationToken cancellationToken)
    {
        Record("set " + identifier);
        return inner.SetValueAsync(identifier, value, cancellationToken);
    }

    private void Record(string identifier)
    {
        lock (_gate)
        {
            _calls.Add(identifier);
        }
    }

    private ValueTask<TValue> Dispatch<TValue>(string identifier, object?[]? args)
    {
        args ??= [];
        var type = typeof(TValue);
        WorkspaceOpenGate? held = null;
        lock (_gate)
        {
            _calls.Add(identifier);
            switch (identifier)
            {
                case WorkspaceJsRuntime.PickWorkspace when type == typeof(string) && args.Length == 0:
                    if (_allPickGates.Any(g => g.HasStarted && !g.IsReleased))
                    {
                        // The browser refuses a second showDirectoryPicker while one is open.
                        _rejectedConcurrentPicks++;
                        throw new JSException("File picker already active.");
                    }
                    if (_armedPickGates.Count > 0)
                    {
                        held = _armedPickGates.Dequeue();
                        // Under the lock, so a second picker can never slip past the check
                        // above. Continuations run asynchronously, so nothing runs inline here.
                        held.MarkStarted();
                    }
                    break;

                case RestoreWorkspace when type == typeof(string) && args is [bool _]:
                    if (_restoreRefusals == 0)
                    {
                        throw RefuseLocked($"{RestoreWorkspace} with no scripted answer");
                    }
                    _restoreRefusals--;
                    return new ValueTask<TValue>(default(TValue)!); // null: not granted

                case WorkspaceJsRuntime.WsProbeWrite
                    when type == typeof(bool) && args.Length == 0 && _probeAnswers.Count > 0:
                    return new ValueTask<TValue>((TValue)(object)_probeAnswers.Dequeue());
            }
        }
        if (held is not null)
        {
            return ForwardWhenReleasedAsync<TValue>(held, identifier, args);
        }
        return inner.InvokeAsync<TValue>(identifier, args);
    }

    private async ValueTask<TValue> ForwardWhenReleasedAsync<TValue>(
        WorkspaceOpenGate held, string identifier, object?[] args)
    {
        await held.Gate.ConfigureAwait(false);
        return await inner.InvokeAsync<TValue>(identifier, args).ConfigureAwait(false);
    }

    private UnexpectedWorkspaceOpenJsCallException RefuseLocked(string detail)
    {
        _unexpected.Add(detail);
        return new UnexpectedWorkspaceOpenJsCallException(detail);
    }
}
