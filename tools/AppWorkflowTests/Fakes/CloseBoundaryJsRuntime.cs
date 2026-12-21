using System.Text.Json;
using Microsoft.JSInterop;

namespace AppWorkflowTests.Fakes;

/// <summary>A codec call this runtime scripts, made with a shape or bytes it does not expect.
/// It is recorded in <see cref="CloseBoundaryJsRuntime.UnexpectedCalls"/> before it faults, so a
/// production <c>catch</c> that swallows it still fails the harness.</summary>
internal sealed class CloseBoundaryUnexpectedJsCallException(string detail)
    : Exception("CloseBoundaryWorkTests: unscripted JS interop call: " + detail);

/// <summary>A hold on the next <c>wsWrite</c> whose path matches a predicate. It exists for
/// paths production stamps with <c>DateTime.Now</c> (<c>generations/{stamp}-{group}-import.png</c>),
/// which a test cannot name in advance. When a matching write arrives, the runtime turns this
/// into an ordinary exact-path <see cref="WorkspaceWriteHold"/> on the inner
/// <see cref="WorkspaceJsRuntime"/>, and only then forwards the write. Root capture, commit and
/// release semantics are therefore the inner fake's, unchanged.</summary>
internal sealed class CloseBoundaryPatternHold
{
    private readonly TaskCompletionSource<WorkspaceWriteHold> _armed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal CloseBoundaryPatternHold(string description, Func<string, bool> matches)
    {
        Description = description;
        Matches = matches;
    }

    public string Description { get; }

    /// <summary>The exact-path hold, once a matching write has claimed this pattern.</summary>
    public Task<WorkspaceWriteHold> Armed => _armed.Task;

    internal Func<string, bool> Matches { get; }

    internal void Arm(WorkspaceWriteHold hold) => _armed.TrySetResult(hold);

    internal void Disarm() => _armed.TrySetCanceled();
}

/// <summary>Composition of two existing fakes for the close-boundary tests. There is no new
/// workspace model here.
/// <list type="bullet">
/// <item>Every workspace identifier (<c>pickWorkspace</c>, <c>wsProbeWrite</c>, <c>wsRead</c>,
/// <c>wsList</c>, <c>wsWrite</c>, ...) and EVERY identifier not listed below is forwarded
/// untouched to the strict in-memory <see cref="WorkspaceJsRuntime"/>, which answers or refuses
/// and records it. That keeps its holds, root model and key-file rules.</item>
/// <item>Four codec identifiers are answered here, with the argument shapes ImageCodec.cs
/// sends: <c>imageSize(png)</c>, <c>pngPreviewDataUrl(png, maxWidth)</c> and
/// <c>encodePng(w, h, rgba)</c> use the FAKE image format (<see cref="RevisionFakeImage"/>, not
/// PNG). <c>annotatePng(png, regions[])</c> parks on a test-owned
/// <see cref="AnnotationRequest"/> (the record <see cref="ScriptedJsRuntime"/> uses) and never
/// completes on its own.</item>
/// </list>
/// Replies are marshalled the way Blazor does: JSON (web defaults) deserialized into the
/// caller's <c>TValue</c>, which is how ImageCodec's PRIVATE <c>PngDimensions</c> record is
/// built without reflection. The value is re-serialized and must reproduce the reply exactly,
/// so a mismatched result shape is refused rather than defaulted. <c>decodePng</c> is
/// deliberately NOT scripted. No path under test needs it, so any call is refused.</summary>
internal sealed class CloseBoundaryJsRuntime(WorkspaceJsRuntime store) : IJSRuntime
{
    public const string ImageSize = "studioInterop.imageSize";
    public const string PreviewDataUrl = "studioInterop.pngPreviewDataUrl";
    public const string EncodePng = "studioInterop.encodePng";
    public const string AnnotatePng = "studioInterop.annotatePng";

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private readonly List<string> _codecCalls = [];
    private readonly List<string> _unexpected = [];
    private readonly List<AnnotationRequest> _annotations = [];
    private readonly List<CloseBoundaryPatternHold> _patternHolds = [];

    /// <summary>The inner workspace fake: holds, store contents, its own unexpected calls.</summary>
    public WorkspaceJsRuntime Store => store;

    // ---- Test-side setup ----

    /// <summary>Park the next <c>wsWrite</c> whose path satisfies <paramref name="matches"/>.</summary>
    public CloseBoundaryPatternHold HoldNextWriteWhere(string description, Func<string, bool> matches)
    {
        var pattern = new CloseBoundaryPatternHold(description, matches);
        lock (_gate)
        {
            _patternHolds.Add(pattern);
        }
        return pattern;
    }

    /// <summary>Cancel (never complete) every annotation still parked, so a released revision
    /// can never move on to its 5 s countdown or a provider call. Returns how many there were.</summary>
    public int CancelAllPendingAnnotations()
    {
        AnnotationRequest[] snapshot;
        lock (_gate)
        {
            snapshot = _annotations.ToArray();
        }
        return snapshot.Count(request => request.Completion.TrySetCanceled());
    }

    /// <summary>Cleanup: disarm unclaimed pattern holds, then open every inner gate.</summary>
    public void ReleaseAllHolds()
    {
        CloseBoundaryPatternHold[] unclaimed;
        lock (_gate)
        {
            unclaimed = _patternHolds.ToArray();
            _patternHolds.Clear();
        }
        foreach (var pattern in unclaimed)
        {
            pattern.Disarm();
        }
        store.ReleaseAllHolds();
    }

    // ---- Test-side observation ----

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

    /// <summary>Codec calls answered (or refused) by THIS runtime, by identifier.</summary>
    public int Count(string identifier)
    {
        lock (_gate)
        {
            return _codecCalls.Count(c => c == identifier);
        }
    }

    /// <summary>Refusals from this runtime AND from the inner workspace fake.</summary>
    public IReadOnlyList<string> UnexpectedCalls
    {
        get
        {
            lock (_gate)
            {
                return _unexpected.Concat(store.UnexpectedCalls).ToArray();
            }
        }
    }

    // ---- IJSRuntime ----

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        Dispatch<TValue>(identifier, args ?? []) ?? store.InvokeAsync<TValue>(identifier, args);

    public ValueTask<TValue> InvokeAsync<TValue>(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        Dispatch<TValue>(identifier, args ?? []) ?? store.InvokeAsync<TValue>(identifier, cancellationToken, args);

    // Defensive, as in the other fakes: forwarded to the inner fake, which refuses and records.
    public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args) =>
        store.InvokeConstructorAsync(identifier, args);

    public ValueTask<IJSObjectReference> InvokeConstructorAsync(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        store.InvokeConstructorAsync(identifier, cancellationToken, args);

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier) =>
        store.GetValueAsync<TValue>(identifier);

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier, CancellationToken cancellationToken) =>
        store.GetValueAsync<TValue>(identifier, cancellationToken);

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value) =>
        store.SetValueAsync(identifier, value);

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value, CancellationToken cancellationToken) =>
        store.SetValueAsync(identifier, value, cancellationToken);

    /// <summary>The reply for a codec identifier, or null to forward to the workspace fake.
    /// A pattern-matched <c>wsWrite</c> is armed here and then still forwarded.</summary>
    private ValueTask<TValue>? Dispatch<TValue>(string identifier, object?[] args)
    {
        if (identifier == WorkspaceJsRuntime.WsWrite && args is [string writePath, byte[]])
        {
            ArmPatternHold(writePath);
            return null;
        }
        if (identifier is not (ImageSize or PreviewDataUrl or EncodePng or AnnotatePng))
        {
            return null;
        }
        lock (_gate)
        {
            _codecCalls.Add(identifier);
        }
        try
        {
            switch (identifier)
            {
                case ImageSize when args is [byte[] png]:
                {
                    var (width, height) = RevisionFakeImage.Size(png);
                    return Reply<TValue>(identifier, JsonSerializer.Serialize(new { width, height }, Wire));
                }
                case PreviewDataUrl when args is [byte[] png, int maxWidth] && maxWidth > 0:
                    return Reply<TValue>(identifier,
                        JsonSerializer.Serialize(RevisionFakeImage.Preview(png), Wire));

                case EncodePng when args is [int width, int height, byte[] rgba]:
                    return Reply<TValue>(identifier,
                        JsonSerializer.Serialize(RevisionFakeImage.Encode(width, height, rgba), Wire));

                case AnnotatePng when typeof(TValue) == typeof(byte[]) && args is [byte[] png, Array regions]:
                {
                    var completion = new TaskCompletionSource<byte[]>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (_gate)
                    {
                        _annotations.Add(new AnnotationRequest(png.ToArray(), regions.Length, completion));
                    }
                    return new ValueTask<TValue>((Task<TValue>)(object)completion.Task);
                }
            }
        }
        catch (RevisionFakeImageFormatException ex)
        {
            return Refuse<TValue>($"{identifier} ({ex.Message})");
        }
        return Refuse<TValue>($"{identifier} -> {typeof(TValue).Name} with {args.Length} arg(s) of an unexpected shape");
    }

    private void ArmPatternHold(string path)
    {
        CloseBoundaryPatternHold? pattern;
        lock (_gate)
        {
            pattern = _patternHolds.FirstOrDefault(p => p.Matches(path));
            if (pattern is not null)
            {
                _patternHolds.Remove(pattern);
            }
        }
        // Armed on the inner fake BEFORE the write is forwarded, so that write is the one held.
        pattern?.Arm(store.HoldNextWrite(path));
    }

    /// <summary>Blazor-style marshal: JSON to TValue, and TValue back to the same JSON.</summary>
    private ValueTask<TValue> Reply<TValue>(string identifier, string json)
    {
        TValue value;
        try
        {
            value = JsonSerializer.Deserialize<TValue>(json, Wire)!;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return Refuse<TValue>($"{identifier}: reply {json} does not deserialize to {typeof(TValue).Name} ({ex.Message})");
        }
        var echoed = JsonSerializer.Serialize(value, Wire);
        if (echoed != json)
        {
            return Refuse<TValue>($"{identifier}: requested result shape {echoed} differs from scripted reply {json}");
        }
        return new ValueTask<TValue>(value);
    }

    private ValueTask<TValue> Refuse<TValue>(string detail)
    {
        lock (_gate)
        {
            _unexpected.Add(detail);
        }
        return ValueTask.FromException<TValue>(new CloseBoundaryUnexpectedJsCallException(detail));
    }
}
