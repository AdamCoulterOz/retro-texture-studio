using System.Collections.Concurrent;

namespace AppWorkflowTests.Fakes;

internal sealed class WorkspaceHttpForbiddenException(string attempt)
    : Exception($"WorkspacePersistenceTests: HTTP is forbidden (attempted {attempt}).");

/// <summary>The only handler behind <see cref="WorkspaceHarness"/>'s HttpClient. That client
/// is shared by StudioState, GeminiImageClient, OpenAiImageClient and any lazily built
/// ChatGptPlanClient. The handler counts every send, records it as method + host + path only
/// (never headers, query or body) and refuses it by throwing. No socket is opened. This is
/// deliberately a separate type from <see cref="ForbiddenHttpHandler"/>, so this suite does not
/// depend on another worker's files.</summary>
internal sealed class WorkspaceRejectingHttpHandler : HttpMessageHandler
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

    private WorkspaceHttpForbiddenException Refuse(HttpRequestMessage request)
    {
        Interlocked.Increment(ref _sends);
        var attempt = $"{request.Method} {request.RequestUri?.Host}{request.RequestUri?.AbsolutePath}";
        _attempts.Enqueue(attempt);
        return new WorkspaceHttpForbiddenException(attempt);
    }
}
