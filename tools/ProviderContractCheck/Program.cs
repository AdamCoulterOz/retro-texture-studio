// ProviderContractCheck: see README.md. UNRUN until the supervisor builds and runs it.
//
// Exercises the REAL OpenAiImageClient and GeminiImageClient (linked from src/TextureStudio.Core,
// compiled here for net10.0) over HttpClient instances whose ONLY handler is FakeHandler below.
// FakeHandler derives from HttpMessageHandler (not DelegatingHandler): it has no inner handler,
// opens no socket and resolves no name. Every HttpClient in this file is built by Fake.NewClient,
// which always passes a FakeHandler. Every credential is a visibly fake placeholder.
//
// The harness never retries and never classifies errors. StudioState (App) is not built or run.
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TextureStudio.Core.Generation;

namespace ProviderContractCheck;

internal static class Program
{
    private static async Task<int> Main()
    {
        try
        {
            Report.Info("scope: real OpenAiImageClient + GeminiImageClient from linked Core (net10.0 build of " +
                        "net11.0 source); every HttpClient wraps only the in-memory FakeHandler (no inner " +
                        "handler, no sockets); keys are FAKE placeholders; App/StudioState and its retry " +
                        "classifier are not built or executed; this harness never retries.");
            Report.Info($"bounds: handler-enter {C.HandlerEnterTimeout.TotalSeconds:0}s, cancel-complete " +
                        $"{C.CancelCompleteTimeout.TotalSeconds:0}s, handler-hold {C.HandlerHold.TotalSeconds:0}s, " +
                        $"per-check budget {C.TestBudget.TotalSeconds:0}s.");
            try
            {
                await Preflight.RunAsync();
                Report.Info("preflight: FakeHandler round trip, response-disposal tracking and fixtures OK.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"SETUP preflight: {Fmt.Describe(ex)}");
                Console.WriteLine("SUMMARY setup error before any check ran; exit 2");
                return 2;
            }

            await OpenAiChecks.RunAsync();
            await GeminiChecks.RunAsync();
            await ErrorMatrix.RunAsync();
            Report.PrintDisposalObservation();
            Report.PrintSummary();
            return Report.ExitCode;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"SETUP harness: {Fmt.Describe(ex)}");
            Console.WriteLine("SUMMARY harness error; exit 2");
            return 2;
        }
    }
}

/// <summary>Synthetic constants. Nothing here is a real credential, model or endpoint the harness contacts.</summary>
internal static class C
{
    public const string FakeOpenAiKey = "FAKE-OPENAI-KEY-placeholder-not-a-credential";
    // Contains '/', '+', '=', '&' and a space so the query escaping is actually exercised.
    public const string FakeGeminiKey = "FAKE-GEMINI-KEY/placeholder+not=a&credential 0";
    public const string OpenAiModel = "gpt-image-synthetic-test-model";
    public const string GeminiModel = "synthetic-gemini-image-test-model";
    public const string OpenAiSize = "1024x1024";
    // Quotes, non-ASCII, markup characters and a newline: must survive JSON and multipart unchanged.
    public const string Prompt = "Synthetic prompt: redraw cell \"A\" \u2014 caf\u00e9 \u2713 <&>\nsecond line";

    // The endpoints below are what the client source hard-codes (OpenAiImageClient.cs:13,35;
    // GeminiImageClient.cs:11,55). They are compared as strings; they are never contacted.
    public const string OpenAiGenerations = "https://api.openai.com/v1/images/generations";
    public const string OpenAiEdits = "https://api.openai.com/v1/images/edits";
    public const string GeminiHost = "generativelanguage.googleapis.com";

    public static readonly TimeSpan HandlerEnterTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CancelCompleteTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan HandlerHold = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan TestBudget = TimeSpan.FromSeconds(20);
}

internal static class Fixtures
{
    /// <summary>PNG signature + labelled marker + index-dependent bytes. Not a decodable PNG: neither
    /// client inspects image content, so none is needed.</summary>
    public static byte[] InputImage(int index)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        bytes.AddRange(Encoding.ASCII.GetBytes($"SYNTHETIC-INPUT-{index:D2}|"));
        for (var k = 0; k < 64; k++)
        {
            bytes.Add((byte)((index * 37 + k * 11 + 5) % 256));
        }
        return bytes.ToArray();
    }

    public static byte[][] InputImages(int count) => Enumerable.Range(0, count).Select(InputImage).ToArray();

    /// <summary>Every byte value 0..255 appears, so the base64 contains '+' and '/'.</summary>
    public static readonly byte[] OutputImage =
        [.. Encoding.ASCII.GetBytes("SYNTHETIC-OUTPUT|"), .. Enumerable.Range(0, 256).Select(i => (byte)(255 - i))];

    public static readonly string OutputB64 = Convert.ToBase64String(OutputImage);

    public static string Pattern(int length)
    {
        const string alphabet = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = alphabet[(i * 7 + i / alphabet.Length) % alphabet.Length];
        }
        return new string(chars);
    }
}

internal sealed class HarnessFault(string message) : Exception(message);

internal sealed class HandlerHoldExpired(string message) : Exception(message);

internal delegate Task<byte[]> ClientCall(HttpClient http, CancellationToken ct);

// ---------------------------------------------------------------- fake transport

internal sealed record PartSnapshot(string? Name, string? FileName, string? MediaType, byte[] Bytes);

/// <summary>Snapshot taken INSIDE the fake handler while the outbound request is still alive.</summary>
internal sealed class CapturedRequest
{
    public required HttpMethod Method { get; init; }
    public required Uri? Uri { get; init; }
    public required AuthenticationHeaderValue? Authorization { get; init; }
    public required string? MediaType { get; init; }
    public required string? CharSet { get; init; }
    public required string? Boundary { get; init; }
    public required byte[] Body { get; init; }
    public required IReadOnlyList<PartSnapshot>? Parts { get; init; }
    public required HttpContent? Content { get; init; }

    public static async Task<CapturedRequest> CaptureAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var content = request.Content;
        var type = content?.Headers.ContentType;
        List<PartSnapshot>? parts = null;
        if (content is MultipartFormDataContent form)
        {
            parts = [];
            foreach (var part in form)
            {
                var disposition = part.Headers.ContentDisposition;
                parts.Add(new PartSnapshot(
                    Unquote(disposition?.Name), Unquote(disposition?.FileName),
                    part.Headers.ContentType?.MediaType, await part.ReadAsByteArrayAsync(ct)));
            }
        }
        var body = content is null ? Array.Empty<byte>() : await content.ReadAsByteArrayAsync(ct);
        var boundary = type?.Parameters
            .FirstOrDefault(p => string.Equals(p.Name, "boundary", StringComparison.OrdinalIgnoreCase))?.Value;
        return new CapturedRequest
        {
            Method = request.Method,
            Uri = request.RequestUri,
            Authorization = request.Headers.Authorization,
            MediaType = type?.MediaType,
            CharSet = type?.CharSet,
            Boundary = Unquote(boundary),
            Body = body,
            Parts = parts,
            Content = content,
        };
    }

    private static string? Unquote(string? s) => s?.Trim('"');
}

/// <summary>In-memory terminal handler. No inner handler exists, so nothing can be forwarded.</summary>
internal sealed class FakeHandler(Func<CapturedRequest, CancellationToken, Task<HttpResponseMessage>> respond)
    : HttpMessageHandler
{
    private int _invocations;
    private readonly List<CapturedRequest> _captured = [];
    private readonly List<TrackingResponse> _responses = [];

    /// <summary>Times SendAsync was entered. This is the "fake send" count.</summary>
    public int Invocations => Volatile.Read(ref _invocations);
    public bool EnteredWithCancelledToken { get; private set; }

    public int ResponseCount { get { lock (_responses) { return _responses.Count; } } }
    public bool AllResponsesDisposed { get { lock (_responses) { return _responses.All(r => r.Disposed); } } }
    public CapturedRequest? FirstCaptured { get { lock (_captured) { return _captured.FirstOrDefault(); } } }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref _invocations);
        if (ct.IsCancellationRequested)
        {
            // Honour an already-cancelled token, as any real handler would.
            EnteredWithCancelledToken = true;
            ct.ThrowIfCancellationRequested();
        }
        var captured = await CapturedRequest.CaptureAsync(request, ct);
        lock (_captured)
        {
            _captured.Add(captured);
        }
        var response = await respond(captured, ct);
        if (response is not TrackingResponse tracked)
        {
            throw new HarnessFault("fake responder must return a TrackingResponse");
        }
        lock (_responses)
        {
            _responses.Add(tracked);
        }
        return tracked;
    }
}

internal sealed class TrackingContent : HttpContent
{
    private readonly byte[] _bytes;

    public TrackingContent(byte[] bytes, string mediaType)
    {
        _bytes = bytes;
        Headers.ContentType = new MediaTypeHeaderValue(mediaType) { CharSet = "utf-8" };
    }

    public bool Disposed { get; private set; }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        stream.WriteAsync(_bytes, 0, _bytes.Length);

    protected override bool TryComputeLength(out long length)
    {
        length = _bytes.Length;
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

/// <summary>Records whether the CLIENT disposed the response it was handed (its own `using`).</summary>
internal sealed class TrackingResponse : HttpResponseMessage
{
    public TrackingResponse(HttpStatusCode status, TrackingContent content) : base(status)
    {
        Content = content;
        TrackedContent = content;
    }

    public TrackingContent TrackedContent { get; }
    public bool Disposed { get; private set; }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

internal static class Fake
{
    public static readonly List<TrackingResponse> AllResponses = [];

    public static TrackingResponse Respond(HttpStatusCode status, string body, string mediaType = "application/json")
    {
        var response = new TrackingResponse(status, new TrackingContent(Encoding.UTF8.GetBytes(body), mediaType));
        lock (AllResponses)
        {
            AllResponses.Add(response);
        }
        return response;
    }

    public static Task<HttpResponseMessage> RespondAsync(HttpStatusCode status, string body) =>
        Task.FromResult<HttpResponseMessage>(Respond(status, body));

    /// <summary>The only way this harness builds an HttpClient. No blanket timeout (as in the App),
    /// so any cancellation observed comes from the test's own token.</summary>
    public static HttpClient NewClient(FakeHandler handler) =>
        new(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
}

// ---------------------------------------------------------------- reporting

internal sealed class Scope(string name)
{
    private readonly List<string> _failures = [];

    public string Name { get; } = name;
    public IReadOnlyList<string> Failures { get { lock (_failures) { return _failures.ToArray(); } } }

    public void Fail(string message)
    {
        lock (_failures)
        {
            _failures.Add(message);
        }
    }

    public bool True(bool condition, string message)
    {
        if (!condition)
        {
            Fail(message);
        }
        return condition;
    }

    public bool Eq<T>(T expected, T actual, string what)
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual))
        {
            return true;
        }
        Fail($"{what}: expected {Fmt.Show(expected)}, got {Fmt.Show(actual)}");
        return false;
    }

    public bool Text(string expected, string? actual, string what)
    {
        if (actual is null)
        {
            Fail($"{what}: expected {Fmt.Q(expected)}, got null");
            return false;
        }
        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            return true;
        }
        var i = 0;
        while (i < expected.Length && i < actual.Length && expected[i] == actual[i])
        {
            i++;
        }
        Fail($"{what}: differs at index {i} (expected length {expected.Length}, actual {actual.Length}); " +
             $"expected {Fmt.Q(Fmt.Window(expected, i))}, got {Fmt.Q(Fmt.Window(actual, i))}");
        return false;
    }

    public bool Bytes(byte[] expected, byte[]? actual, string what)
    {
        if (actual is null)
        {
            Fail($"{what}: expected {expected.Length} bytes, got null");
            return false;
        }
        if (new ReadOnlySpan<byte>(expected).SequenceEqual(new ReadOnlySpan<byte>(actual)))
        {
            return true;
        }
        var i = 0;
        while (i < expected.Length && i < actual.Length && expected[i] == actual[i])
        {
            i++;
        }
        Fail($"{what}: expected {expected.Length} bytes, got {actual.Length}; first difference at index {i}");
        return false;
    }
}

internal static class Report
{
    private static readonly List<(string Name, bool Pass)> Results = [];
    private static int _setupErrors;

    public static void Info(string line) => Console.WriteLine($"INFO {line}");

    public static void Setup(string name, Exception ex)
    {
        _setupErrors++;
        Console.WriteLine($"SETUP {name}: {Fmt.Describe(ex)}");
    }

    public static void Emit(Scope s, string passDetail)
    {
        var failures = s.Failures;
        var pass = failures.Count == 0;
        Results.Add((s.Name, pass));
        Console.WriteLine(pass ? $"PASS {s.Name}: {passDetail}" : $"FAIL {s.Name}: {string.Join(" | ", failures)}");
    }

    /// <summary>Runs one labelled check with a hard time budget. Assertion failures and unexpected
    /// client exceptions are FAILs; a HarnessFault is a setup error.</summary>
    public static async Task Run(string name, Func<Scope, Task<string>> body)
    {
        var s = new Scope(name);
        var detail = "";
        try
        {
            var task = body(s);
            if (await Task.WhenAny(task, Task.Delay(C.TestBudget)) != task)
            {
                s.Fail($"did not finish within {C.TestBudget.TotalSeconds:0}s (hang guard)");
            }
            else
            {
                detail = await task;
            }
        }
        catch (Exception ex) when (Fmt.IsHarnessFault(ex))
        {
            Setup(name, ex);
            return;
        }
        catch (Exception ex)
        {
            s.Fail($"unexpected {Fmt.Describe(ex)}");
        }
        Emit(s, detail);
    }

    public static int Passed => Results.Count(r => r.Pass);
    public static int Failed => Results.Count(r => !r.Pass);
    public static int ExitCode => _setupErrors > 0 ? 2 : Failed > 0 ? 1 : 0;

    public static void PrintDisposalObservation()
    {
        List<TrackingResponse> all;
        lock (Fake.AllResponses)
        {
            all = [.. Fake.AllResponses];
        }
        Info($"disposal: {all.Count(r => r.Disposed)}/{all.Count} fake responses disposed by the clients " +
             "(asserted per check where a response was produced); " +
             $"{all.Count(r => r.TrackedContent.Disposed)}/{all.Count} response contents disposed " +
             "(observed only: content disposal via HttpResponseMessage.Dispose is framework behaviour, not asserted).");
    }

    public static void PrintSummary()
    {
        foreach (var group in Results.GroupBy(r => Group(r.Name)))
        {
            Console.WriteLine($"SUMMARY group {group.Key}: {group.Count(r => r.Pass)} PASS, {group.Count(r => !r.Pass)} FAIL");
        }
        foreach (var kind in Results.Where(r => r.Name.StartsWith("matrix/", StringComparison.Ordinal))
                     .GroupBy(r => r.Name[(r.Name.LastIndexOf('/') + 1)..]))
        {
            Console.WriteLine($"SUMMARY matrix */{kind.Key}: {kind.Count(r => r.Pass)} PASS, {kind.Count(r => !r.Pass)} FAIL");
        }
        Console.WriteLine($"SUMMARY total: {Passed} PASS, {Failed} FAIL, {_setupErrors} SETUP " +
                          $"of {Results.Count + _setupErrors} checks; exit {ExitCode}");
    }

    private static string Group(string name)
    {
        var parts = name.Split('/');
        return parts.Length >= 3 ? $"{parts[0]}/{parts[1]}" : parts[0];
    }
}

internal static class Fmt
{
    public static string Q(string? s) => s is null ? "null" : JsonSerializer.Serialize(s);

    public static string Window(string s, int at)
    {
        var start = Math.Max(0, at - 20);
        var length = Math.Min(60, s.Length - start);
        return (start > 0 ? "..." : "") + s.Substring(start, length) + (start + length < s.Length ? "..." : "");
    }

    public static string Show(object? v) => v switch
    {
        null => "null",
        string s => Q(s),
        HttpStatusCode code => $"{(int)code} ({code})",
        _ => v.ToString() ?? "null",
    };

    public static string Describe(Exception ex)
    {
        var message = ex.Message.Replace("\r", "\\r").Replace("\n", "\\n");
        return $"{ex.GetType().Name}: {(message.Length > 300 ? message[..300] + "..." : message)}";
    }

    public static bool IsHarnessFault(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is HarnessFault)
            {
                return true;
            }
            if (e is AggregateException agg && agg.InnerExceptions.Any(inner => IsHarnessFault(inner)))
            {
                return true;
            }
        }
        return false;
    }
}

internal static class J
{
    public static string Keys(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object ? Sorted(e.EnumerateObject().Select(p => p.Name)) : $"<{e.ValueKind}>";

    public static string Sorted(IEnumerable<string> names) =>
        string.Join(",", names.OrderBy(n => n, StringComparer.Ordinal));

    public static bool TryGet(JsonElement e, string name, out JsonElement value)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out value))
        {
            return true;
        }
        value = default;
        return false;
    }

    public static string? Str(JsonElement e, string name) =>
        TryGet(e, name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static byte[]? FromB64(string? s)
    {
        if (s is null)
        {
            return null;
        }
        try
        {
            return Convert.FromBase64String(s);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

// ---------------------------------------------------------------- shared check pieces

internal static class Common
{
    public static void OneSendResponseDisposed(Scope s, FakeHandler handler)
    {
        s.Eq(1, handler.Invocations, "fake handler sends (exactly one, no retry)");
        s.Eq(1, handler.ResponseCount, "fake responses produced");
        s.True(handler.AllResponsesDisposed, "client disposed the HttpResponseMessage it received");
    }

    public static void ExpectExact<T>(Scope s, Exception? error, string expectedMessage) where T : Exception
    {
        if (error is null)
        {
            s.Fail($"expected {typeof(T).Name}, but the call returned");
            return;
        }
        if (s.True(error.GetType() == typeof(T), $"expected exactly {typeof(T).Name}, got {Fmt.Describe(error)}"))
        {
            s.Text(expectedMessage, error.Message, "exception message");
        }
    }

    public static async Task<(byte[]? Result, Exception? Error)> Invoke(Func<Task<byte[]>> call)
    {
        try
        {
            return (await call(), null);
        }
        catch (Exception ex) when (!Fmt.IsHarnessFault(ex))
        {
            return (null, ex);
        }
    }

    /// <summary>Observation only: whether the request content the client created is still readable
    /// after the call. HttpRequestMessage exposes no "disposed" flag, so this relies on HttpContent
    /// throwing ObjectDisposedException after disposal, which is framework behaviour. Never asserted.</summary>
    public static async Task ProbeRequestContent(string label, FakeHandler handler)
    {
        var content = handler.FirstCaptured?.Content;
        string observed;
        if (content is null)
        {
            observed = "no request content captured";
        }
        else
        {
            try
            {
                var bytes = await content.ReadAsByteArrayAsync();
                observed = $"still readable after the call returned ({bytes.Length} bytes)";
            }
            catch (ObjectDisposedException)
            {
                observed = "ObjectDisposedException on read after the call (disposed)";
            }
            catch (Exception ex)
            {
                observed = $"read threw {Fmt.Describe(ex)}";
            }
        }
        Report.Info($"request-content-after-call {label}: {observed} (observation only, not asserted)");
    }
}

internal static class CancelChecks
{
    /// <summary>Token cancelled before the call. The fake would answer 200 with a valid image, so a
    /// client that dropped the token would RETURN bytes and fail this check.</summary>
    public static async Task<string> BeforeSend(Scope s, ClientCall call, string successBody)
    {
        var handler = new FakeHandler((_, _) => Fake.RespondAsync(HttpStatusCode.OK, successBody));
        using var http = Fake.NewClient(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var task = call(http, cts.Token);
        if (await Task.WhenAny(task, Task.Delay(C.CancelCompleteTimeout)) != task)
        {
            s.Fail($"pre-cancelled call still pending after {C.CancelCompleteTimeout.TotalSeconds:0}s");
            return "";
        }
        Exception? error = null;
        try
        {
            await task;
        }
        catch (Exception ex) when (!Fmt.IsHarnessFault(ex))
        {
            error = ex;
        }
        if (error is null)
        {
            s.Fail("pre-cancelled call returned image bytes instead of cancelling");
        }
        else
        {
            s.True(error is OperationCanceledException, $"expected OperationCanceledException, got {Fmt.Describe(error)}");
        }
        s.Eq(0, handler.ResponseCount, "fake responses produced (the 200 must never be produced)");
        s.True(handler.Invocations <= 1, $"fake handler entered {handler.Invocations} times (at most once, no retry)");
        return $"{error?.GetType().Name}; handler entered {handler.Invocations}x " +
               $"(with cancelled token: {handler.EnteredWithCancelledToken}; 0 or 1 accepted, framework-dependent); " +
               "0 responses produced";
    }

    /// <summary>The fake handler holds (bounded) until its token is cancelled. The test cancels only
    /// after the handler has signalled entry, so the cancel lands while the send is in flight.</summary>
    public static async Task<string> WhileHandlerAwaits(Scope s, ClientCall call)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawCancel = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHandler(async (_, ct) =>
        {
            entered.TrySetResult();
            try
            {
                await Task.Delay(C.HandlerHold, ct);
            }
            catch (OperationCanceledException)
            {
                sawCancel.TrySetResult(true);
                throw;
            }
            sawCancel.TrySetResult(false);
            throw new HandlerHoldExpired(
                $"fake handler held {C.HandlerHold.TotalSeconds:0}s without observing cancellation");
        });
        using var http = Fake.NewClient(handler);
        using var cts = new CancellationTokenSource();
        var task = call(http, cts.Token);
        await Task.WhenAny(entered.Task, task, Task.Delay(C.HandlerEnterTimeout));
        if (!entered.Task.IsCompleted)
        {
            cts.Cancel();
            s.Fail(task.IsCompleted
                ? $"call finished before reaching the fake handler: {Outcome(task)}"
                : $"fake handler not entered within {C.HandlerEnterTimeout.TotalSeconds:0}s");
            return "";
        }
        cts.Cancel();
        if (await Task.WhenAny(task, Task.Delay(C.CancelCompleteTimeout)) != task)
        {
            s.Fail($"call still pending {C.CancelCompleteTimeout.TotalSeconds:0}s after Cancel(): " +
                   "the token did not reach the in-flight send");
            return "";
        }
        Exception? error = null;
        try
        {
            await task;
        }
        catch (Exception ex) when (!Fmt.IsHarnessFault(ex))
        {
            error = ex;
        }
        if (error is null)
        {
            s.Fail("call returned bytes after cancellation");
        }
        else
        {
            s.True(error is OperationCanceledException, $"expected OperationCanceledException, got {Fmt.Describe(error)}");
        }
        await Task.WhenAny(sawCancel.Task, Task.Delay(C.CancelCompleteTimeout));
        s.True(sawCancel.Task.IsCompletedSuccessfully && sawCancel.Task.Result,
               "the fake handler's own token observed the cancellation");
        s.Eq(1, handler.Invocations, "fake handler sends (exactly one, no retry)");
        s.Eq(0, handler.ResponseCount, "fake responses produced");
        return $"{error?.GetType().Name} after cancel mid-send; handler token cancelled; 1 send, 0 responses";
    }

    private static string Outcome(Task task) =>
        task.IsFaulted ? Fmt.Describe(task.Exception!.GetBaseException())
        : task.IsCanceled ? "cancelled"
        : "returned";
}

// ---------------------------------------------------------------- OpenAI

internal static class OpenAiChecks
{
    public static ClientCall PromptOnly(string? quality = null) => (http, ct) =>
        new OpenAiImageClient(http).GenerateImageAsync(C.FakeOpenAiKey, C.OpenAiModel, C.Prompt, [], C.OpenAiSize, quality, ct);

    private static ClientCall WithInputs(IReadOnlyList<byte[]> inputs, string? quality) => (http, ct) =>
        new OpenAiImageClient(http).GenerateImageAsync(C.FakeOpenAiKey, C.OpenAiModel, C.Prompt, inputs, C.OpenAiSize, quality, ct);

    public static string SuccessBody() => """{"data":[{"b64_json":"@B64"}]}""".Replace("@B64", Fixtures.OutputB64);

    public static async Task RunAsync()
    {
        await Report.Run("openai/prompt-only/json-quality-null", s => PromptOnlyJson(s, null));
        await Report.Run("openai/prompt-only/json-quality-empty-omitted", s => PromptOnlyJson(s, ""));
        await Report.Run("openai/prompt-only/json-quality-high", s => PromptOnlyJson(s, "high"));
        await Report.Run("openai/multipart/3-inputs-quality-high", s => Multipart(s, 3, "high"));
        await Report.Run("openai/multipart/2-inputs-quality-null", s => Multipart(s, 2, null));
        await Report.Run("openai/no-image/empty-data-array", s => NoImage(s, """{"data":[]}"""));
        await Report.Run("openai/no-image/empty-b64_json", s => NoImage(s, """{"data":[{"b64_json":""}]}"""));
        await Report.Run("openai/cancel/before-send", s => CancelChecks.BeforeSend(s, PromptOnly(), SuccessBody()));
        await Report.Run("openai/cancel/while-handler-awaits", s => CancelChecks.WhileHandlerAwaits(s, PromptOnly()));
        foreach (var (length, label) in new[] { (300, "300-unchanged"), (301, "301-cut-to-300"), (1000, "1000-cut-to-300") })
        {
            await Report.Run($"openai/error-message/body-{label}", s => ErrorMessage(s, length));
        }
    }

    private static void Bearer(Scope s, CapturedRequest req)
    {
        s.Eq("Bearer", req.Authorization?.Scheme, "Authorization scheme");
        s.Text(C.FakeOpenAiKey, req.Authorization?.Parameter, "Authorization bearer token (fake placeholder)");
        s.True(req.Uri?.AbsoluteUri.Contains("FAKE-OPENAI", StringComparison.Ordinal) != true, "key absent from URL");
    }

    private static async Task<string> PromptOnlyJson(Scope s, string? quality)
    {
        var expectQuality = quality is { Length: > 0 };
        var inspected = 0;
        var seenKeys = "";
        var handler = new FakeHandler((req, _) =>
        {
            // Runs INSIDE the fake handler, against the live outbound request.
            inspected++;
            s.Eq("POST", req.Method.Method, "method");
            s.Text(C.OpenAiGenerations, req.Uri?.AbsoluteUri, "endpoint");
            Bearer(s, req);
            s.Eq("application/json", req.MediaType, "content media type");
            s.Eq("utf-8", req.CharSet?.ToLowerInvariant(), "content charset");
            s.True(req.Parts is null, "prompt-only request is not multipart");
            using var doc = JsonDocument.Parse((ReadOnlyMemory<byte>)req.Body);
            var root = doc.RootElement;
            seenKeys = J.Keys(root);
            var expectedKeys = expectQuality
                ? new[] { "model", "prompt", "quality", "size" }
                : new[] { "model", "prompt", "size" };
            s.Eq(J.Sorted(expectedKeys), seenKeys, "JSON property set");
            s.Text(C.OpenAiModel, J.Str(root, "model"), "JSON model");
            s.Text(C.Prompt, J.Str(root, "prompt"), "JSON prompt (quotes, non-ASCII, newline round-trip)");
            s.Text(C.OpenAiSize, J.Str(root, "size"), "JSON size");
            if (expectQuality)
            {
                s.Text(quality!, J.Str(root, "quality"), "JSON quality");
            }
            return Fake.RespondAsync(HttpStatusCode.OK, SuccessBody());
        });
        using var http = Fake.NewClient(handler);
        var result = await PromptOnly(quality)(http, CancellationToken.None);
        s.Eq(1, inspected, "in-handler inspections");
        s.Bytes(Fixtures.OutputImage, result, "decoded data[0].b64_json");
        Common.OneSendResponseDisposed(s, handler);
        await Common.ProbeRequestContent($"openai/json(quality={Fmt.Q(quality)})", handler);
        return $"POST /v1/images/generations, Bearer <fake>, JSON {{{seenKeys}}}, {result.Length} bytes decoded";
    }

    private static async Task<string> Multipart(Scope s, int count, string? quality)
    {
        var inputs = Fixtures.InputImages(count);
        var originals = inputs.Select(i => (byte[])i.Clone()).ToArray();
        var inspected = 0;
        var handler = new FakeHandler((req, _) =>
        {
            inspected++;
            InspectMultipart(s, req, originals, quality);
            return Fake.RespondAsync(HttpStatusCode.OK, SuccessBody());
        });
        using var http = Fake.NewClient(handler);
        var result = await WithInputs(inputs, quality)(http, CancellationToken.None);
        s.Eq(1, inspected, "in-handler inspections");
        s.Bytes(Fixtures.OutputImage, result, "decoded data[0].b64_json");
        for (var i = 0; i < count; i++)
        {
            s.Bytes(originals[i], inputs[i], $"caller's input {i} unchanged");
        }
        Common.OneSendResponseDisposed(s, handler);
        await Common.ProbeRequestContent($"openai/multipart({count} inputs)", handler);
        return $"POST /v1/images/edits, multipart text fields + {count} image[] parts in input order " +
               $"(structural and on the wire), quality {(quality is { Length: > 0 } ? "present" : "absent")}";
    }

    private static void InspectMultipart(Scope s, CapturedRequest req, byte[][] inputs, string? quality)
    {
        s.Eq("POST", req.Method.Method, "method");
        s.Text(C.OpenAiEdits, req.Uri?.AbsoluteUri, "endpoint");
        Bearer(s, req);
        s.Eq("multipart/form-data", req.MediaType, "content media type");
        s.True(!string.IsNullOrEmpty(req.Boundary), "multipart boundary present");
        if (!s.True(req.Parts is not null, "content is MultipartFormDataContent"))
        {
            return;
        }
        var expectedText = new Dictionary<string, string>
        {
            ["model"] = C.OpenAiModel,
            ["prompt"] = C.Prompt,
            ["size"] = C.OpenAiSize,
        };
        if (quality is { Length: > 0 })
        {
            expectedText["quality"] = quality;
        }
        var textParts = req.Parts!.Where(p => p.FileName is null).ToList();
        var fileParts = req.Parts!.Where(p => p.FileName is not null).ToList();
        s.Eq(J.Sorted(expectedText.Keys), J.Sorted(textParts.Select(p => p.Name ?? "<no name>")),
             "text field names (each exactly once, nothing extra)");
        foreach (var (name, value) in expectedText)
        {
            var matches = textParts.Where(p => p.Name == name).ToList();
            if (matches.Count == 1)
            {
                s.Text(value, Encoding.UTF8.GetString(matches[0].Bytes), $"field '{name}' value");
            }
        }
        if (s.Eq(inputs.Length, fileParts.Count, "file part count"))
        {
            for (var i = 0; i < inputs.Length; i++)
            {
                var part = fileParts[i];
                s.Eq("image[]", part.Name, $"file part {i} field name");
                s.Eq("image/png", part.MediaType, $"file part {i} content type");
                s.True(!string.IsNullOrEmpty(part.FileName), $"file part {i} has a filename");
                s.Bytes(inputs[i], part.Bytes, $"file part {i} bytes (input order)");
            }
        }
        // Wire level: the serialized body carries the inputs in order and the boundary delimiter.
        var position = 0;
        for (var i = 0; i < inputs.Length; i++)
        {
            var found = new ReadOnlySpan<byte>(req.Body, position, req.Body.Length - position)
                .IndexOf(new ReadOnlySpan<byte>(inputs[i]));
            if (found < 0)
            {
                s.Fail($"wire body: input {i} bytes not found after offset {position} (missing or out of order)");
                break;
            }
            position += found + inputs[i].Length;
        }
        if (!string.IsNullOrEmpty(req.Boundary))
        {
            var delimiter = Encoding.ASCII.GetBytes("--" + req.Boundary);
            s.True(new ReadOnlySpan<byte>(req.Body).IndexOf(new ReadOnlySpan<byte>(delimiter)) >= 0,
                   "wire body contains the boundary delimiter");
        }
    }

    private static async Task<string> NoImage(Scope s, string body)
    {
        var handler = new FakeHandler((_, _) => Fake.RespondAsync(HttpStatusCode.OK, body));
        using var http = Fake.NewClient(handler);
        var (result, error) = await Common.Invoke(() => PromptOnly()(http, CancellationToken.None));
        s.True(result is null, "no bytes returned");
        var expected = $"OpenAI returned no image ({body}).";
        Common.ExpectExact<InvalidOperationException>(s, error, expected);
        Common.OneSendResponseDisposed(s, handler);
        return $"InvalidOperationException {Fmt.Q(expected)}";
    }

    /// <summary>Message only (status metadata is the matrix's job). Source: OpenAiImageClient.cs:70,83-84,
    /// 300 chars, no ellipsis.</summary>
    private static async Task<string> ErrorMessage(Scope s, int length)
    {
        var body = Fixtures.Pattern(length);
        var handler = new FakeHandler((_, _) => Fake.RespondAsync(HttpStatusCode.BadRequest, body));
        using var http = Fake.NewClient(handler);
        var (_, error) = await Common.Invoke(() => PromptOnly()(http, CancellationToken.None));
        var expected = "OpenAI API 400: " + (length <= 300 ? body : body[..300]);
        if (s.True(error is HttpRequestException, $"expected HttpRequestException, got {(error is null ? "a return" : Fmt.Describe(error))}"))
        {
            s.Text(expected, error!.Message, "message");
        }
        Common.OneSendResponseDisposed(s, handler);
        return $"message = prefix + {Math.Min(length, 300)} of {length} body chars, no suffix";
    }
}

// ---------------------------------------------------------------- Gemini

internal static class GeminiChecks
{
    public static ClientCall GeminiCall(
        IReadOnlyList<byte[]> inputs, string? imageSize, string? aspectRatio = null,
        double? topP = null, string? thinkingLevel = null) => (http, ct) =>
        new GeminiImageClient(http).GenerateImageAsync(
            C.FakeGeminiKey, C.GeminiModel, C.Prompt, inputs, imageSize, aspectRatio, topP, thinkingLevel, ct);

    /// <summary>The ONLY difference between the casing variants is the two key names.</summary>
    private static string InlineImageBody(string partKey, string mimeKey) =>
        """{"candidates":[{"content":{"parts":[{"@PART":{"@MIME":"image/png","data":"@B64"}}]},"finishReason":"STOP"}]}"""
            .Replace("@PART", partKey).Replace("@MIME", mimeKey).Replace("@B64", Fixtures.OutputB64);

    private sealed record ConfigExpectation(
        string[] ConfigKeys, string[]? ImageConfigKeys = null, string? ImageSize = null,
        string? AspectRatio = null, double? TopP = null, string? ThinkingLevel = null);

    public static async Task RunAsync()
    {
        // Request shape: expectations are written out by hand from GeminiImageClient.cs:24-53.
        await Report.Run("gemini/request/minimal-no-optional-config", s => RequestShape(s,
            0, null, null, null, null, new ConfigExpectation(["responseModalities"])));
        await Report.Run("gemini/request/aspect-without-size-is-dropped", s => RequestShape(s,
            0, null, "16:9", null, null, new ConfigExpectation(["responseModalities"])));
        await Report.Run("gemini/request/size-only", s => RequestShape(s,
            1, "2K", null, null, null,
            new ConfigExpectation(["imageConfig", "responseModalities"], ["imageSize"], "2K")));
        await Report.Run("gemini/request/full-config-3-inputs", s => RequestShape(s,
            3, "1K", "3:2", 0.85, "high",
            new ConfigExpectation(["imageConfig", "responseModalities", "thinkingConfig", "topP"],
                ["aspectRatio", "imageSize"], "1K", "3:2", 0.85, "high")));
        await Report.Run("gemini/request/topP-zero-kept-whitespace-thinking-omitted", s => RequestShape(s,
            0, null, null, 0.0, "   ", new ConfigExpectation(["responseModalities", "topP"], TopP: 0.0)));

        await Report.Run("gemini/response/inlineData-camelCase", s => ImageResponse(s,
            InlineImageBody("inlineData", "mimeType")));
        await Report.Run("gemini/response/inline_data-snake_case", s => ImageResponse(s,
            InlineImageBody("inline_data", "mime_type")));
        await Report.Run("gemini/response/text-part-then-image", s => ImageResponse(s,
            """{"candidates":[{"content":{"parts":[{"text":"Synthetic caption."},{"inlineData":{"mimeType":"image/png","data":"@B64"}}]}}]}"""
                .Replace("@B64", Fixtures.OutputB64)));
        await Report.Run("gemini/response/image-in-second-candidate", s => ImageResponse(s,
            """{"candidates":[{"finishReason":"SYNTHETIC_FINISH_REASON"},{"content":{"parts":[{"inlineData":{"mimeType":"image/png","data":"@B64"}}]}}]}"""
                .Replace("@B64", Fixtures.OutputB64)));

        // Diagnostics: expected strings hand-derived from GeminiImageClient.cs:66-110,125.
        await Report.Run("gemini/diagnostic/block-reason", s => Diagnostic(s,
            """{"promptFeedback":{"blockReason":"SYNTHETIC_BLOCK_REASON"}}""",
            "Gemini blocked the prompt: SYNTHETIC_BLOCK_REASON."));
        await Report.Run("gemini/diagnostic/text-only-stop", s => Diagnostic(s,
            """{"candidates":[{"content":{"parts":[{"text":"Synthetic text reply only."}]},"finishReason":"STOP"}]}""",
            "Gemini returned no image (model replied with text instead: \"Synthetic text reply only.\")."));
        await Report.Run("gemini/diagnostic/finish-reason-only", s => Diagnostic(s,
            """{"candidates":[{"finishReason":"SYNTHETIC_FINISH_REASON"}]}""",
            "Gemini returned no image (finish reason SYNTHETIC_FINISH_REASON)."));
        await Report.Run("gemini/diagnostic/finish-reason-and-text", s => Diagnostic(s,
            """{"candidates":[{"content":{"parts":[{"text":"Synthetic refusal text."}]},"finishReason":"SYNTHETIC_FINISH_REASON"}]}""",
            "Gemini returned no image (finish reason SYNTHETIC_FINISH_REASON; model said: \"Synthetic refusal text.\")."));
        const string noCandidates = """{"candidates":[]}""";
        await Report.Run("gemini/diagnostic/no-candidates", s => Diagnostic(s,
            noCandidates, $"Gemini returned no image (response: {noCandidates})."));
        const string stopEmpty = """{"candidates":[{"content":{"parts":[]},"finishReason":"STOP"}]}""";
        await Report.Run("gemini/diagnostic/stop-with-empty-parts", s => Diagnostic(s,
            stopEmpty, $"Gemini returned no image (response: {stopEmpty})."));
        var longText = Fixtures.Pattern(450);
        await Report.Run("gemini/diagnostic/long-text-cut-to-400-plus-ellipsis", s => Diagnostic(s,
            """{"candidates":[{"content":{"parts":[{"text":"@TEXT"}]},"finishReason":"STOP"}]}""".Replace("@TEXT", longText),
            $"Gemini returned no image (model replied with text instead: \"{longText[..400]}\u2026\")."));

        await Report.Run("gemini/cancel/before-send", s => CancelChecks.BeforeSend(
            s, GeminiCall([], "1K"), InlineImageBody("inlineData", "mimeType")));
        await Report.Run("gemini/cancel/while-handler-awaits", s => CancelChecks.WhileHandlerAwaits(
            s, GeminiCall([], "1K")));
        foreach (var (length, label) in new[] { (400, "400-unchanged"), (401, "401-cut-to-400-plus-ellipsis"), (1000, "1000-cut-to-400-plus-ellipsis") })
        {
            await Report.Run($"gemini/error-message/body-{label}", s => ErrorMessage(s, length));
        }
    }

    private static async Task<string> RequestShape(
        Scope s, int count, string? imageSize, string? aspectRatio, double? topP, string? thinkingLevel,
        ConfigExpectation expect)
    {
        var inputs = Fixtures.InputImages(count);
        var originals = inputs.Select(i => (byte[])i.Clone()).ToArray();
        var inspected = 0;
        var seenConfig = "";
        var handler = new FakeHandler((req, _) =>
        {
            // Runs INSIDE the fake handler, against the live outbound request.
            inspected++;
            seenConfig = InspectRequest(s, req, originals, expect);
            return Fake.RespondAsync(HttpStatusCode.OK, InlineImageBody("inlineData", "mimeType"));
        });
        using var http = Fake.NewClient(handler);
        var result = await GeminiCall(inputs, imageSize, aspectRatio, topP, thinkingLevel)(http, CancellationToken.None);
        s.Eq(1, inspected, "in-handler inspections");
        s.Bytes(Fixtures.OutputImage, result, "decoded inline image");
        Common.OneSendResponseDisposed(s, handler);
        await Common.ProbeRequestContent($"gemini/json({count} inputs)", handler);
        return $"POST /v1beta/models/{C.GeminiModel}:generateContent?key=<fake, escaped>; text + {count} " +
               $"inline_data part(s) in order; generationConfig {{{seenConfig}}}";
    }

    private static string InspectRequest(Scope s, CapturedRequest req, byte[][] inputs, ConfigExpectation expect)
    {
        s.Eq("POST", req.Method.Method, "method");
        if (s.True(req.Uri is not null, "request URI present"))
        {
            var uri = req.Uri!;
            s.Eq("https", uri.Scheme, "scheme");
            s.Eq(C.GeminiHost, uri.Host, "host");
            s.Text($"/v1beta/models/{C.GeminiModel}:generateContent", uri.AbsolutePath, "path");
            var pairs = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
            s.Eq(1, pairs.Length, "query parameter count");
            var keyPair = pairs.FirstOrDefault(p => p.StartsWith("key=", StringComparison.Ordinal));
            s.Text(C.FakeGeminiKey, keyPair is null ? null : Uri.UnescapeDataString(keyPair["key=".Length..]),
                   "key query parameter, unescaped (fake placeholder)");
        }
        s.Eq("application/json", req.MediaType, "content media type");
        s.True(req.Parts is null, "request is not multipart");

        using var doc = JsonDocument.Parse((ReadOnlyMemory<byte>)req.Body);
        var root = doc.RootElement;
        s.Eq("contents,generationConfig", J.Keys(root), "top-level properties");

        if (J.TryGet(root, "contents", out var contents) &&
            s.True(contents.ValueKind == JsonValueKind.Array && contents.GetArrayLength() == 1, "contents is a 1-element array"))
        {
            var first = contents[0];
            s.Eq("parts", J.Keys(first), "contents[0] properties");
            if (J.TryGet(first, "parts", out var parts) &&
                s.True(parts.ValueKind == JsonValueKind.Array, "contents[0].parts is an array") &&
                s.Eq(1 + inputs.Length, parts.GetArrayLength(), "part count (text + one per input)"))
            {
                s.Eq("text", J.Keys(parts[0]), "parts[0] properties");
                s.Text(C.Prompt, J.Str(parts[0], "text"), "parts[0].text (prompt round-trip)");
                for (var i = 0; i < inputs.Length; i++)
                {
                    var part = parts[i + 1];
                    s.Eq("inline_data", J.Keys(part), $"parts[{i + 1}] properties");
                    if (J.TryGet(part, "inline_data", out var inline))
                    {
                        s.Eq("data,mime_type", J.Keys(inline), $"parts[{i + 1}].inline_data properties");
                        s.Eq("image/png", J.Str(inline, "mime_type"), $"parts[{i + 1}] mime_type");
                        s.Bytes(inputs[i], J.FromB64(J.Str(inline, "data")), $"parts[{i + 1}] decoded bytes = input {i}");
                    }
                }
            }
        }

        if (!J.TryGet(root, "generationConfig", out var config))
        {
            s.Fail("generationConfig missing");
            return "";
        }
        var seen = J.Keys(config);
        s.Eq(J.Sorted(expect.ConfigKeys), seen, "generationConfig properties");
        if (J.TryGet(config, "responseModalities", out var modalities))
        {
            s.Eq("[\"IMAGE\"]", modalities.GetRawText().Replace(" ", ""), "responseModalities");
        }
        if (expect.ImageConfigKeys is not null && J.TryGet(config, "imageConfig", out var imageConfig))
        {
            s.Eq(J.Sorted(expect.ImageConfigKeys), J.Keys(imageConfig), "imageConfig properties");
            s.Eq(expect.ImageSize, J.Str(imageConfig, "imageSize"), "imageConfig.imageSize");
            if (expect.AspectRatio is not null)
            {
                s.Eq(expect.AspectRatio, J.Str(imageConfig, "aspectRatio"), "imageConfig.aspectRatio");
            }
        }
        if (expect.TopP is not null && J.TryGet(config, "topP", out var topP))
        {
            s.True(topP.ValueKind == JsonValueKind.Number && topP.GetDouble() == expect.TopP.Value,
                   $"topP: expected number {expect.TopP.Value}, got {topP.GetRawText()}");
        }
        if (expect.ThinkingLevel is not null && J.TryGet(config, "thinkingConfig", out var thinking))
        {
            s.Eq("thinkingLevel", J.Keys(thinking), "thinkingConfig properties");
            s.Eq(expect.ThinkingLevel, J.Str(thinking, "thinkingLevel"), "thinkingConfig.thinkingLevel");
        }
        return seen;
    }

    private static async Task<string> ImageResponse(Scope s, string body)
    {
        var handler = new FakeHandler((_, _) => Fake.RespondAsync(HttpStatusCode.OK, body));
        using var http = Fake.NewClient(handler);
        var (result, error) = await Common.Invoke(() => GeminiCall([], "1K")(http, CancellationToken.None));
        if (error is not null)
        {
            s.Fail($"expected image bytes, got {Fmt.Describe(error)}");
        }
        s.Bytes(Fixtures.OutputImage, result, "decoded inline image");
        Common.OneSendResponseDisposed(s, handler);
        return $"{result?.Length ?? 0} bytes decoded exactly";
    }

    private static async Task<string> Diagnostic(Scope s, string body, string expectedMessage)
    {
        var handler = new FakeHandler((_, _) => Fake.RespondAsync(HttpStatusCode.OK, body));
        using var http = Fake.NewClient(handler);
        var (result, error) = await Common.Invoke(() => GeminiCall([], "1K")(http, CancellationToken.None));
        s.True(result is null, "no bytes returned");
        Common.ExpectExact<InvalidOperationException>(s, error, expectedMessage);
        Common.OneSendResponseDisposed(s, handler);
        return $"InvalidOperationException {Fmt.Q(expectedMessage)}";
    }

    /// <summary>Message only (status metadata is the matrix's job). Source: GeminiImageClient.cs:60,125,
    /// 400 chars then U+2026.</summary>
    private static async Task<string> ErrorMessage(Scope s, int length)
    {
        var body = Fixtures.Pattern(length);
        var handler = new FakeHandler((_, _) => Fake.RespondAsync(HttpStatusCode.BadRequest, body));
        using var http = Fake.NewClient(handler);
        var (_, error) = await Common.Invoke(() => GeminiCall([], "1K")(http, CancellationToken.None));
        var expected = "Gemini API 400: " + (length <= 400 ? body : body[..400] + "\u2026");
        if (s.True(error is HttpRequestException, $"expected HttpRequestException, got {(error is null ? "a return" : Fmt.Describe(error))}"))
        {
            s.Text(expected, error!.Message, "message");
        }
        Common.OneSendResponseDisposed(s, handler);
        return length <= 400
            ? $"message = prefix + all {length} body chars"
            : $"message = prefix + 400 of {length} body chars + U+2026";
    }
}

// ---------------------------------------------------------------- non-success status matrix

/// <summary>For every row and both clients: one fake send of the given status/body, then three
/// separately reported expectations. status-code is the REQUIRED metadata the current Core does not
/// set (HttpRequestException(string) leaves StatusCode null), so it is predicted to FAIL until Core
/// passes the status. The assertion is deliberately not relaxed to the current behaviour.</summary>
internal static class ErrorMatrix
{
    private static readonly (int Code, string Body)[] Rows =
    [
        (400, "size 500x500 rejected"),
        (403, "UNAVAILABLE"),
        (429, "synthetic 429 control body"),
        (500, "synthetic 500 control body"),
        (502, "synthetic 502 control body"),
        (503, "synthetic 503 control body"),
        (504, "synthetic 504 control body"),
        (401, "synthetic 401 control body"),
    ];

    public static async Task RunAsync()
    {
        foreach (var (code, body) in Rows)
        {
            await Case("openai", code, body, OpenAiChecks.PromptOnly(), $"OpenAI API {code}: {body}");
        }
        foreach (var (code, body) in Rows)
        {
            await Case("gemini", code, body, GeminiChecks.GeminiCall([], "1K"), $"Gemini API {code}: {body}");
        }
    }

    private static async Task Case(string client, int code, string body, ClientCall call, string expectedMessage)
    {
        var prefix = $"matrix/{client}/{code}";
        var status = new Scope($"{prefix}/status-code");
        var message = new Scope($"{prefix}/message-intact");
        var once = new Scope($"{prefix}/one-send-response-disposed");
        var handler = new FakeHandler((_, _) => Fake.RespondAsync((HttpStatusCode)code, body));
        Exception? error = null;
        var returned = false;
        var hung = false;
        try
        {
            using var http = Fake.NewClient(handler);
            var task = call(http, CancellationToken.None);
            if (await Task.WhenAny(task, Task.Delay(C.TestBudget)) != task)
            {
                hung = true;
            }
            else
            {
                await task;
                returned = true;
            }
        }
        catch (Exception ex) when (Fmt.IsHarnessFault(ex))
        {
            Report.Setup(prefix, ex);
            return;
        }
        catch (Exception ex)
        {
            error = ex;
        }

        var outcome = hung ? $"call did not finish within {C.TestBudget.TotalSeconds:0}s"
            : returned ? "call returned bytes instead of throwing"
            : error is not HttpRequestException ? $"expected HttpRequestException, got {Fmt.Describe(error!)}"
            : null;
        if (outcome is not null)
        {
            status.Fail(outcome);
            message.Fail(outcome);
        }
        else
        {
            var hre = (HttpRequestException)error!;
            status.Eq<HttpStatusCode?>((HttpStatusCode)code, hre.StatusCode, "HttpRequestException.StatusCode");
            message.Text(expectedMessage, hre.Message, "HttpRequestException.Message");
        }
        Common.OneSendResponseDisposed(once, handler);
        Report.Emit(status, $"StatusCode = {code}");
        Report.Emit(message, Fmt.Q(expectedMessage));
        Report.Emit(once, "exactly 1 fake send (no retry), response disposed");
    }
}

// ---------------------------------------------------------------- preflight (setup)

internal static class Preflight
{
    public static async Task RunAsync()
    {
        var handler = new FakeHandler((_, _) => Fake.RespondAsync(HttpStatusCode.OK, "preflight-ok"));
        TrackingResponse tracked;
        using (var http = Fake.NewClient(handler))
        {
            // ".invalid" is reserved and never resolves; it is never attempted either: FakeHandler answers.
            var response = await http.GetAsync("https://preflight.invalid/self-test");
            var text = await response.Content.ReadAsStringAsync();
            if (text != "preflight-ok")
            {
                throw new HarnessFault($"fake round trip returned {Fmt.Q(text)}");
            }
            if (response is not TrackingResponse t)
            {
                throw new HarnessFault("HttpClient did not hand back the fake's own response object");
            }
            tracked = t;
            if (handler.Invocations != 1 || handler.ResponseCount != 1 || handler.FirstCaptured is null)
            {
                throw new HarnessFault($"fake handler bookkeeping wrong: {handler.Invocations} sends, {handler.ResponseCount} responses");
            }
            if (tracked.Disposed)
            {
                throw new HarnessFault("response reported disposed before Dispose was called");
            }
            response.Dispose();
        }
        if (!tracked.Disposed)
        {
            throw new HarnessFault("disposal tracking did not observe HttpResponseMessage.Dispose");
        }

        var inputs = Fixtures.InputImages(4);
        for (var i = 0; i < inputs.Length; i++)
        {
            for (var j = 0; j < inputs.Length; j++)
            {
                if (i != j && new ReadOnlySpan<byte>(inputs[j]).IndexOf(new ReadOnlySpan<byte>(inputs[i])) >= 0)
                {
                    throw new HarnessFault($"fixture input {i} occurs inside input {j}; wire-order check would be ambiguous");
                }
            }
        }
        if (Fixtures.Pattern(1000).Length != 1000 || !Fixtures.OutputB64.Contains('+') || !Fixtures.OutputB64.Contains('/'))
        {
            throw new HarnessFault("fixture self-check failed");
        }
        lock (Fake.AllResponses)
        {
            Fake.AllResponses.Clear();
        }
    }
}
