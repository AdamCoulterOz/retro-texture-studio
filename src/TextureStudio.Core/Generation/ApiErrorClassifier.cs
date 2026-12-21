namespace TextureStudio.Core.Generation;

/// <summary>Decides whether a failed provider request is worth re-sending. Lives in Core so
/// the classification can be unit-tested directly; the studio's retry loop calls it.</summary>
public static class ApiErrorClassifier
{
    /// <summary>Status-first classification of a failed provider request.
    /// <list type="bullet">
    /// <item>Anything that is not itself an <see cref="HttpRequestException"/> is
    /// <c>false</c>. Inner exceptions are never inspected, so cancellations, timeouts and
    /// wrapped HTTP errors are not retried.</item>
    /// <item>When <see cref="HttpRequestException.StatusCode"/> is set, it alone decides:
    /// <c>true</c> only for 429, 500, 502, 503 and 504. Every other status (including 408,
    /// 501 and other 5xx) is <c>false</c>, and the message/body text is not read, so a
    /// reply such as a 400 mentioning "500x500" or a 403 saying "UNAVAILABLE" is not
    /// retried.</item>
    /// <item>Only when <see cref="HttpRequestException.StatusCode"/> is <c>null</c> does
    /// the legacy text check apply: <c>true</c> if <see cref="Exception.Message"/> contains
    /// one of seven markers — <c>" 429"</c>, <c>" 500"</c>, <c>" 502"</c>, <c>" 503"</c>,
    /// <c>" 504"</c> (each with its leading space), <c>"RESOURCE_EXHAUSTED"</c> or
    /// <c>"UNAVAILABLE"</c> — matched ordinally and case-sensitively.</item>
    /// </list>
    /// For the Gemini and OpenAI clients' message formats this only narrows what the
    /// previous text-only check retried; it never adds a retry that check would not have
    /// made.</summary>
    public static bool IsTransient(Exception ex)
    {
        if (ex is not HttpRequestException http)
        {
            return false;
        }

        if (http.StatusCode is { } status)
        {
            return (int)status is 429 or 500 or 502 or 503 or 504;
        }

        return http.Message.Contains(" 429") || http.Message.Contains(" 500") ||
               http.Message.Contains(" 502") || http.Message.Contains(" 503") ||
               http.Message.Contains(" 504") ||
               http.Message.Contains("RESOURCE_EXHAUSTED") ||
               http.Message.Contains("UNAVAILABLE");
    }
}
