using System.Text.Json;
using Microsoft.JSInterop;

namespace AppWorkflowTests.Fakes;

/// <summary>One <c>studioInterop.annotatePng</c> call: the exact sheet bytes the real
/// ImageCodec sent and the regions array as JSON (how a browser would receive it).</summary>
internal sealed record RevisionAnnotation(byte[] SourcePng, string RegionsJson);

/// <summary>Thrown (as a faulted ValueTask) for every interop call this runtime has not
/// scripted, or a scripted one with the wrong argument shape or result shape. Always recorded
/// in <see cref="RevisionJsRuntime.UnexpectedCalls"/> first, so a production catch that
/// swallows it still fails the run.</summary>
internal sealed class RevisionUnexpectedJsCallException(string detail)
    : Exception("AppWorkflowTests (revision): unscripted JS interop call: " + detail);

/// <summary>A strict, scripted <see cref="IJSRuntime"/> for the revision persistence tests.
///
/// Scripted identifiers (argument shapes taken from WorkspaceService.cs and ImageCodec.cs):
/// <list type="bullet">
/// <item><c>pickWorkspace()</c> → the fake root name; <c>wsProbeWrite()</c> → true</item>
/// <item><c>wsRead(path)</c> or <c>wsRead(path, strict)</c> / <c>wsList(path)</c> /
/// <c>wsWrite(path, bytes)</c> → the in-memory <see cref="RevisionFakeStore"/> only. Both wsRead
/// modes answer the same (the store's only failure is absence → null); the mode is recorded in
/// <see cref="ReadCalls"/>.</item>
/// <item><c>decodePng(png)</c>, <c>encodePng(w, h, rgba)</c>, <c>imageSize(png)</c>,
/// <c>pngPreviewDataUrl(png, maxWidth)</c> → the FAKE format (<see cref="RevisionFakeImage"/>)</item>
/// <item><c>annotatePng(png, regions[])</c> → "ANNO"+png</item>
/// </list>
/// Results are produced the way Blazor marshals them: as JSON (web defaults) deserialized into
/// the caller's <c>TValue</c>. That is how ImageCodec's PRIVATE result records
/// (DecodedImage, PngDimensions) are constructed without reflection on production types. The
/// value is re-serialized and must reproduce the same JSON exactly, so a TValue whose shape does
/// not match the scripted reply is refused instead of silently defaulting.
///
/// Every call completes synchronously (an already-completed or already-faulted ValueTask); there
/// is no browser, no file system and no network behind it. A test can arm a fault on a scripted
/// identifier; every later call of it then faults with a <see cref="JSException"/>.</summary>
internal sealed class RevisionJsRuntime(RevisionFakeStore store) : IJSRuntime
{
    public const string PickWorkspace = "studioInterop.pickWorkspace";
    public const string ProbeWrite = "studioInterop.wsProbeWrite";
    public const string WsRead = "studioInterop.wsRead";
    public const string WsList = "studioInterop.wsList";
    public const string WsWrite = "studioInterop.wsWrite";
    public const string DecodePng = "studioInterop.decodePng";
    public const string EncodePng = "studioInterop.encodePng";
    public const string ImageSize = "studioInterop.imageSize";
    public const string PreviewDataUrl = "studioInterop.pngPreviewDataUrl";
    public const string AnnotatePng = "studioInterop.annotatePng";

    private static readonly HashSet<string> Scripted =
    [
        PickWorkspace, ProbeWrite, WsRead, WsList, WsWrite,
        DecodePng, EncodePng, ImageSize, PreviewDataUrl, AnnotatePng,
    ];

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private readonly List<string> _calls = [];
    private readonly List<string> _unexpected = [];
    private readonly List<string> _triggeredFaults = [];
    private readonly HashSet<string> _armedFaults = new(StringComparer.Ordinal);
    private readonly List<RevisionAnnotation> _annotations = [];
    private readonly List<WorkspaceReadCall> _reads = [];

    /// <summary>Every well-formed <c>wsRead</c> that reached the store, in order, with its strict
    /// argument as sent (null = one-argument call).</summary>
    public IReadOnlyList<WorkspaceReadCall> ReadCalls
    {
        get { lock (_gate) { return _reads.ToArray(); } }
    }

    public IReadOnlyList<string> Calls
    {
        get { lock (_gate) { return _calls.ToArray(); } }
    }

    public IReadOnlyList<string> UnexpectedCalls
    {
        get { lock (_gate) { return _unexpected.ToArray(); } }
    }

    /// <summary>Identifiers whose armed fault actually fired, once per faulted call.</summary>
    public IReadOnlyList<string> TriggeredFaults
    {
        get { lock (_gate) { return _triggeredFaults.ToArray(); } }
    }

    public IReadOnlyList<RevisionAnnotation> Annotations
    {
        get { lock (_gate) { return _annotations.ToArray(); } }
    }

    public int Count(string identifier)
    {
        lock (_gate)
        {
            return _calls.Count(c => c == identifier);
        }
    }

    /// <summary>From now on every call of <paramref name="identifier"/> faults.</summary>
    public void ArmFault(string identifier)
    {
        if (!Scripted.Contains(identifier))
        {
            throw new ArgumentException($"'{identifier}' is not a scripted identifier.", nameof(identifier));
        }
        lock (_gate)
        {
            _armedFaults.Add(identifier);
        }
    }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        Dispatch<TValue>(identifier, args ?? []);

    public ValueTask<TValue> InvokeAsync<TValue>(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        Dispatch<TValue>(identifier, args ?? []);

    // Defensive, as in ScriptedJsRuntime: if the referenced IJSRuntime declares these (newer
    // JSInterop), they are refused and recorded; if it does not, they are inert extra methods.
    public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args) =>
        Refuse<IJSObjectReference>("new " + identifier);

    public ValueTask<IJSObjectReference> InvokeConstructorAsync(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        Refuse<IJSObjectReference>("new " + identifier);

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier) =>
        Refuse<TValue>("get " + identifier);

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier, CancellationToken cancellationToken) =>
        Refuse<TValue>("get " + identifier);

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value) =>
        new(Refuse<object?>("set " + identifier).AsTask());

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value, CancellationToken cancellationToken) =>
        new(Refuse<object?>("set " + identifier).AsTask());

    private ValueTask<TValue> Dispatch<TValue>(string identifier, object?[] args)
    {
        lock (_gate)
        {
            _calls.Add(identifier);
            if (_armedFaults.Contains(identifier))
            {
                _triggeredFaults.Add(identifier);
                return ValueTask.FromException<TValue>(
                    new JSException($"AppWorkflowTests (revision): scripted {identifier} failure."));
            }
        }
        try
        {
            switch (identifier)
            {
                case PickWorkspace when args is []:
                    return Reply<TValue>(identifier, JsonSerializer.Serialize(RevisionFakeStore.RootName, Wire));

                case ProbeWrite when args is []:
                    return Reply<TValue>(identifier, "true");

                case WsRead when WorkspaceJsRuntime.TryReadArgs(args, out var path, out var strict):
                    lock (_gate)
                    {
                        _reads.Add(new WorkspaceReadCall(path, strict));
                    }
                    return Reply<TValue>(identifier, JsonSerializer.Serialize(store.Read(path), Wire));

                case WsList when args is [string path]:
                    return Reply<TValue>(identifier, JsonSerializer.Serialize(store.List(path), Wire));

                case WsWrite when args is [string path, byte[] bytes]:
                    return store.TryWrite(path, bytes)
                        ? new ValueTask<TValue>(default(TValue)!)
                        : ValueTask.FromException<TValue>(new JSException(
                            $"AppWorkflowTests (revision): scripted refusal writing '{path}'."));

                case DecodePng when args is [byte[] png]:
                {
                    var (width, height, rgba) = RevisionFakeImage.Decode(png);
                    return Reply<TValue>(identifier,
                        JsonSerializer.Serialize(new { width, height, pixels = rgba }, Wire));
                }

                case EncodePng when args is [int width, int height, byte[] rgba]:
                    return Reply<TValue>(identifier,
                        JsonSerializer.Serialize(RevisionFakeImage.Encode(width, height, rgba), Wire));

                case ImageSize when args is [byte[] png]:
                {
                    var (width, height) = RevisionFakeImage.Size(png);
                    return Reply<TValue>(identifier, JsonSerializer.Serialize(new { width, height }, Wire));
                }

                case PreviewDataUrl when args is [byte[] png, int maxWidth] && maxWidth > 0:
                    return Reply<TValue>(identifier,
                        JsonSerializer.Serialize(RevisionFakeImage.Preview(png), Wire));

                case AnnotatePng when args is [byte[] png, Array regions]:
                    lock (_gate)
                    {
                        _annotations.Add(new RevisionAnnotation(
                            png.ToArray(), JsonSerializer.Serialize<object>(regions, Wire)));
                    }
                    return Reply<TValue>(identifier,
                        JsonSerializer.Serialize(RevisionFakeImage.Annotated(png), Wire));
            }
        }
        catch (Exception ex) when (ex is RevisionFakeImageFormatException or RevisionStorePathException)
        {
            return Refuse<TValue>($"{identifier} ({ex.Message})");
        }
        return Refuse<TValue>($"{identifier} with argument shape [{string.Join(", ", args.Select(Shape))}]");
    }

    /// <summary>Blazor-style marshal: JSON → TValue, then TValue → JSON must reproduce the
    /// scripted reply exactly (catches a TValue whose shape differs from what was scripted).</summary>
    private ValueTask<TValue> Reply<TValue>(string identifier, string json)
    {
        TValue value;
        try
        {
            value = JsonSerializer.Deserialize<TValue>(json, Wire)!;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return Refuse<TValue>($"{identifier}: reply {json} does not deserialize to the requested type ({ex.Message})");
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
        return ValueTask.FromException<TValue>(new RevisionUnexpectedJsCallException(detail));
    }

    private static string Shape(object? arg) => arg switch
    {
        null => "null",
        string => "string",
        byte[] bytes => $"byte[{bytes.Length}]",
        int => "int",
        bool => "bool",
        Array array => $"array[{array.Length}]",
        _ => "object",
    };
}
