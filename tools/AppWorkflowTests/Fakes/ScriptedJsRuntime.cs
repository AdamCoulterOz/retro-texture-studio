using Microsoft.JSInterop;

namespace AppWorkflowTests.Fakes;

/// <summary>One <c>studioInterop.annotatePng</c> call made by the REAL
/// <c>ImageCodec.AnnotatePngAsync</c>: the sheet bytes it passed, how many outline regions it
/// marshalled, and the completion the test alone controls (result, fault or cancel).</summary>
internal sealed record AnnotationRequest(
    byte[] SourcePng, int RegionCount, TaskCompletionSource<byte[]> Completion);

/// <summary>Thrown for every JS interop call the harness has not scripted. Recorded too, so a
/// production <c>catch</c> that swallows it still shows up in <see cref="ScriptedJsRuntime.UnexpectedCalls"/>.</summary>
internal sealed class UnexpectedJsCallException(string identifier, Type resultType)
    : Exception($"AppWorkflowTests: unscripted JS interop call '{identifier}' " +
                $"(result type {resultType.Name}). Only '{ScriptedJsRuntime.AnnotatePng}' is scripted.");

/// <summary>A narrowly scripted <see cref="IJSRuntime"/>. Exactly ONE identifier is answered:
/// <c>studioInterop.annotatePng</c> with result type <c>byte[]</c> and the
/// <c>(byte[] png, Array regions)</c> argument shape <c>ImageCodec.AnnotatePngAsync</c> sends.
/// Each such call gets a fresh, test-controlled <see cref="TaskCompletionSource{TResult}"/>
/// (continuations run asynchronously) and never completes on its own. Everything else —
/// workspace reads/writes, decode/encode, previews, pickers — is recorded and refused by
/// throwing. No browser, no file system, no network.</summary>
internal sealed class ScriptedJsRuntime : IJSRuntime
{
    public const string AnnotatePng = "studioInterop.annotatePng";

    private readonly object _gate = new();
    private readonly List<string> _calls = [];
    private readonly List<string> _unexpected = [];
    private readonly List<AnnotationRequest> _annotations = [];

    /// <summary>Every interop identifier invoked, scripted or not, in order.</summary>
    public IReadOnlyList<string> Calls
    {
        get { lock (_gate) { return _calls.ToArray(); } }
    }

    public int CallCount
    {
        get { lock (_gate) { return _calls.Count; } }
    }

    /// <summary>Every refused call (identifier and requested result type).</summary>
    public IReadOnlyList<string> UnexpectedCalls
    {
        get { lock (_gate) { return _unexpected.ToArray(); } }
    }

    /// <summary>How many annotation requests the real ImageCodec has made.</summary>
    public int AnnotationCount
    {
        get { lock (_gate) { return _annotations.Count; } }
    }

    public AnnotationRequest Annotation(int index)
    {
        lock (_gate)
        {
            return _annotations[index];
        }
    }

    /// <summary>Cleanup: cancel every annotation the test has not settled. Cancelled — never
    /// completed with bytes — so no released workflow can proceed toward a countdown or a
    /// provider call. Returns how many were still pending.</summary>
    public int CancelAllPendingAnnotations()
    {
        AnnotationRequest[] snapshot;
        lock (_gate)
        {
            snapshot = _annotations.ToArray();
        }
        var cancelled = 0;
        foreach (var request in snapshot)
        {
            if (request.Completion.TrySetCanceled())
            {
                cancelled++;
            }
        }
        return cancelled;
    }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        Dispatch<TValue>(identifier, args);

    public ValueTask<TValue> InvokeAsync<TValue>(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        Dispatch<TValue>(identifier, args);

    // Defensive: newer Microsoft.JSInterop versions add these members to IJSRuntime (as default
    // interface implementations, as far as this harness assumes). Declaring them publicly makes
    // any such call fail loudly AND be recorded. If the referenced interface lacks them they
    // are inert extra methods. Production code under test calls none of them.
    public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args) =>
        throw Refuse("new " + identifier, typeof(IJSObjectReference));

    public ValueTask<IJSObjectReference> InvokeConstructorAsync(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        throw Refuse("new " + identifier, typeof(IJSObjectReference));

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier) =>
        throw Refuse("get " + identifier, typeof(TValue));

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier, CancellationToken cancellationToken) =>
        throw Refuse("get " + identifier, typeof(TValue));

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value) =>
        throw Refuse("set " + identifier, typeof(TValue));

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value, CancellationToken cancellationToken) =>
        throw Refuse("set " + identifier, typeof(TValue));

    private ValueTask<TValue> Dispatch<TValue>(string identifier, object?[]? args)
    {
        if (identifier == AnnotatePng && typeof(TValue) == typeof(byte[]) &&
            args is [byte[] png, Array regions])
        {
            var completion = new TaskCompletionSource<byte[]>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _calls.Add(identifier);
                _annotations.Add(new AnnotationRequest(png, regions.Length, completion));
            }
            return new ValueTask<TValue>((Task<TValue>)(object)completion.Task);
        }
        throw Refuse(identifier, typeof(TValue));
    }

    private UnexpectedJsCallException Refuse(string identifier, Type resultType)
    {
        lock (_gate)
        {
            _calls.Add(identifier);
            _unexpected.Add($"{identifier} -> {resultType.Name}");
        }
        return new UnexpectedJsCallException(identifier, resultType);
    }
}
