using System.Collections.Concurrent;

namespace AppWorkflowTests.Fakes;

internal sealed class HarnessHttpForbiddenException(string attempt)
    : Exception($"AppWorkflowTests: HTTP is forbidden in this harness (attempted {attempt}).");

/// <summary>The only handler behind the harness's <see cref="HttpClient"/> (shared by
/// StudioState, GeminiImageClient, OpenAiImageClient and any ChatGptPlanClient StudioState
/// builds). Every send is counted, recorded as method + host + path only (never headers, query
/// or body, so the dummy key can never be echoed), and refused by throwing. No socket is ever
/// opened. Tests assert <see cref="Sends"/> == 0 and the harness re-checks it on dispose.</summary>
internal sealed class ForbiddenHttpHandler : HttpMessageHandler
{
    private int _sends;
    private readonly ConcurrentQueue<string> _attempts = new();

    public int Sends => Volatile.Read(ref _sends);

    public IReadOnlyCollection<string> Attempts => _attempts.ToArray();

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw Refuse(request);

    protected override HttpResponseMessage Send(
        HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw Refuse(request);

    private HarnessHttpForbiddenException Refuse(HttpRequestMessage request)
    {
        Interlocked.Increment(ref _sends);
        var attempt = $"{request.Method} {request.RequestUri?.Host}{request.RequestUri?.AbsolutePath}";
        _attempts.Enqueue(attempt);
        return new HarnessHttpForbiddenException(attempt);
    }
}
