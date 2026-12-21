using System.Net;
using System.Text;
using System.Text.Json;

namespace AppWorkflowTests.Fakes;

/// <summary>A request the canned handler would not answer. Thrown to the caller; also recorded.</summary>
internal sealed class RevisionHttpRefusedException(string detail)
    : Exception("AppWorkflowTests (revision): HTTP request refused: " + detail);

/// <summary>One accepted Gemini generateContent request. The query key is never stored, only
/// whether it was exactly the fixture literal.</summary>
internal sealed record RevisionGeminiRequest(
    string Method, string Host, string Path, bool UsedFixtureKey, string Prompt,
    IReadOnlyList<byte[]> InlineImages);

/// <summary>One canned reply: status code and a JSON body.</summary>
internal sealed record RevisionGeminiReply(HttpStatusCode Status, string Body);

/// <summary>The ONLY handler behind the revision tests' HttpClient. It is a terminal
/// <see cref="HttpMessageHandler"/> (not a DelegatingHandler): there is no inner handler to
/// forward to and no socket is ever opened.
///
/// It answers only a POST to
/// <c>https://generativelanguage.googleapis.com/v1beta/models/gemini-3-pro-image:generateContent?key=offlinefixturekey</c>
/// (the shape GeminiImageClient.GenerateImageAsync builds), and only while a canned reply is
/// queued. Anything else — another host, path, method, key, an unparseable body, or a request
/// with no reply queued — is counted, recorded (method + host + path only) and refused by
/// throwing. A refusal is not an HttpRequestException with a status, so StudioState's retry
/// classifier never treats it as transient.</summary>
internal sealed class RevisionGeminiHandler : HttpMessageHandler
{
    public const string Host = "generativelanguage.googleapis.com";
    public const string ModelPath = "/v1beta/models/gemini-3-pro-image:generateContent";

    private readonly object _gate = new();
    private readonly Queue<RevisionGeminiReply> _replies = new();
    private readonly List<RevisionGeminiRequest> _requests = [];
    private readonly List<string> _refused = [];
    private int _sends;

    /// <summary>Every send attempt, accepted or refused.</summary>
    public int Sends => Volatile.Read(ref _sends);

    public IReadOnlyList<RevisionGeminiRequest> Requests
    {
        get { lock (_gate) { return _requests.ToArray(); } }
    }

    public IReadOnlyList<string> Refused
    {
        get { lock (_gate) { return _refused.ToArray(); } }
    }

    /// <summary>Runs after a canned reply is chosen and before it is returned — the moment the
    /// paid request has "succeeded". Tests use it to arm post-provider interop faults.</summary>
    public Action? AfterReply { get; set; }

    public void Enqueue(RevisionGeminiReply reply)
    {
        lock (_gate)
        {
            _replies.Enqueue(reply);
        }
    }

    /// <summary>200 with one candidate carrying <paramref name="image"/> as inlineData — the
    /// response field GeminiImageClient reads first.</summary>
    public static RevisionGeminiReply ImageReply(byte[] image) =>
        new(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        role = "model",
                        parts = new[]
                        {
                            new { inlineData = new { mimeType = "image/png", data = Convert.ToBase64String(image) } },
                        },
                    },
                    finishReason = "STOP",
                },
            },
        }));

    /// <summary>A non-transient 400 (ApiErrorClassifier retries only 429/500/502/503/504).</summary>
    public static RevisionGeminiReply BadRequest() =>
        new(HttpStatusCode.BadRequest,
            """{"error":{"code":400,"message":"AppWorkflowTests fixture: invalid argument","status":"INVALID_ARGUMENT"}}""");

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _sends);
        var uri = request.RequestUri;
        var where = $"{request.Method} {uri?.Host}{uri?.AbsolutePath}";
        var usedFixtureKey = uri?.Query == "?key=" + RevisionSeed.FixtureKey;
        if (request.Method != HttpMethod.Post || uri is null || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host != Host || uri.AbsolutePath != ModelPath || !usedFixtureKey)
        {
            throw Refuse(where + (usedFixtureKey ? "" : " (query is not exactly the fixture key)"));
        }

        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        string prompt;
        List<byte[]> images;
        try
        {
            (prompt, images) = ParseGenerateContent(body);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or
                                       FormatException or IndexOutOfRangeException)
        {
            throw Refuse($"{where} (unexpected body shape: {ex.Message})");
        }

        RevisionGeminiReply reply;
        lock (_gate)
        {
            if (!_replies.TryDequeue(out var next))
            {
                _refused.Add(where + " (no canned reply queued)");
                throw new RevisionHttpRefusedException(where + " (no canned reply queued)");
            }
            reply = next;
            _requests.Add(new RevisionGeminiRequest(
                request.Method.Method, uri.Host, uri.AbsolutePath, usedFixtureKey, prompt, images));
        }
        AfterReply?.Invoke();
        return new HttpResponseMessage(reply.Status)
        {
            Content = new StringContent(reply.Body, Encoding.UTF8, "application/json"),
            RequestMessage = request,
        };
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw Refuse($"synchronous {request.Method} {request.RequestUri?.Host}{request.RequestUri?.AbsolutePath}");

    /// <summary>contents[0].parts: text parts joined as the prompt, inline_data parts decoded.</summary>
    private static (string Prompt, List<byte[]> Images) ParseGenerateContent(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var parts = doc.RootElement.GetProperty("contents")[0].GetProperty("parts");
        var text = new List<string>();
        var images = new List<byte[]>();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var t))
            {
                text.Add(t.GetString() ?? "");
            }
            else if (part.TryGetProperty("inline_data", out var inline) ||
                     part.TryGetProperty("inlineData", out inline))
            {
                images.Add(Convert.FromBase64String(inline.GetProperty("data").GetString() ?? ""));
            }
        }
        return (string.Join("\n", text), images);
    }

    private RevisionHttpRefusedException Refuse(string detail)
    {
        lock (_gate)
        {
            _refused.Add(detail);
        }
        return new RevisionHttpRefusedException(detail);
    }
}
