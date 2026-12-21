using Microsoft.JSInterop;

namespace AppWorkflowTests.Fakes;

/// <summary>A thin wrapper over the existing strict <see cref="WorkspaceJsRuntime"/> for
/// <c>ProjectLoadFailureTests</c>. It changes exactly one thing:
/// <list type="bullet">
/// <item><c>studioInterop.wsRead(path)</c> or <c>wsRead(path, strict)</c> for a path scripted
/// with <see cref="FailReadsOf"/> returns a faulted task carrying a <see cref="JSException"/>, in
/// either mode. The inner store is not consulted and not modified.</item>
/// </list>
/// The mode of every well-formed wsRead is recorded in <see cref="ReadModes"/>.
/// Every wsRead path is recorded in <see cref="ReadPaths"/>, so a test can show the load really
/// asked for project.json. Every other call, every unknown identifier, and every wsRead with an
/// unexpected shape is forwarded unchanged to the inner strict fake, which records and refuses
/// whatever it does not mirror.
///
/// IMPORTANT LIMIT. interop.js's <c>wsRead(path, strict = false)</c> has two modes. The default
/// (one-argument) mode resolves null on ANY browser-side failure, exactly as for an absent file.
/// Strict mode, which <c>WorkspaceService.ReadStrictAsync</c> uses for project.json, resolves
/// null only for NotFoundError and rethrows every other error (NotAllowedError,
/// NotReadableError, a lost root). Historical: when this wrapper was written, wsRead had only
/// the swallowing mode, so a rejection could come only from the interop layer itself (the
/// function missing, a marshalling failure, a torn-down JS runtime). This wrapper models a
/// rejection at the C# boundary as a <see cref="JSException"/> in either mode. That stands in
/// for a strict-mode browser rejection or an interop-layer failure; it does not say which. It
/// claims nothing about real filesystem permissions, browser error names, or how Blazor
/// transports a rejected promise.</summary>
internal sealed class ProjectLoadJsRuntime(WorkspaceJsRuntime inner) : IJSRuntime
{
    private readonly object _gate = new();
    private readonly List<string> _calls = [];
    private readonly List<string> _readPaths = [];
    private readonly List<WorkspaceReadCall> _readModes = [];
    private readonly List<string> _scriptedFailures = [];
    private readonly Dictionary<string, string> _failingReads = new(StringComparer.Ordinal);

    public WorkspaceJsRuntime Inner => inner;

    // ---- Test-side setup ----

    /// <summary>Every later <c>wsRead(<paramref name="path"/>)</c> rejects with a
    /// <see cref="JSException"/> carrying <paramref name="message"/>.</summary>
    public void FailReadsOf(string path, string message = "scripted interop failure reading the file")
    {
        lock (_gate)
        {
            _failingReads[path] = message;
        }
    }

    // ---- Test-side observation ----

    /// <summary>Every call that reached this wrapper, in order, forwarded or not.</summary>
    public IReadOnlyList<string> Calls
    {
        get { lock (_gate) { return _calls.ToArray(); } }
    }

    public int CallCount
    {
        get { lock (_gate) { return _calls.Count; } }
    }

    /// <summary>The path argument of every well-formed <c>wsRead</c>, in order.</summary>
    public IReadOnlyList<string> ReadPaths
    {
        get { lock (_gate) { return _readPaths.ToArray(); } }
    }

    /// <summary>Every well-formed <c>wsRead</c>, in order, with its strict argument as sent
    /// (null = one-argument call). Includes the ones this wrapper rejected on purpose.</summary>
    public IReadOnlyList<WorkspaceReadCall> ReadModes
    {
        get { lock (_gate) { return _readModes.ToArray(); } }
    }

    /// <summary>The path of every <c>wsRead</c> this wrapper rejected on purpose.</summary>
    public IReadOnlyList<string> ScriptedFailures
    {
        get { lock (_gate) { return _scriptedFailures.ToArray(); } }
    }

    /// <summary>This wrapper refuses nothing on its own. Every unscripted call is refused and
    /// recorded by the inner strict fake.</summary>
    public IReadOnlyList<string> AllUnexpectedCalls => inner.UnexpectedCalls;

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
        lock (_gate)
        {
            _calls.Add(identifier);
            if (identifier == WorkspaceJsRuntime.WsRead
                && typeof(TValue) == typeof(byte[])
                && WorkspaceJsRuntime.TryReadArgs(args, out var path, out var strict))
            {
                _readPaths.Add(path);
                _readModes.Add(new WorkspaceReadCall(path, strict));
                if (_failingReads.TryGetValue(path, out var message))
                {
                    _scriptedFailures.Add(path);
                    // A faulted task, as a real JSRuntime delivers a JS rejection.
                    return ValueTask.FromException<TValue>(new JSException(message));
                }
            }
        }
        return inner.InvokeAsync<TValue>(identifier, args);
    }
}
