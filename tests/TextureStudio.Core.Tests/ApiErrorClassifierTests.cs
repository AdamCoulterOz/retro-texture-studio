using System.Net;
using System.Text.Json;
using TextureStudio.Core.Generation;

namespace TextureStudio.Core.Tests;

/// <summary>The retry contract for paid provider requests. These assert the DESIRED behaviour:
/// a structured <see cref="HttpRequestException.StatusCode"/> is authoritative (retry exactly
/// 429, 500, 502, 503, 504), and only a status-less exception falls back to the legacy
/// message markers. Nothing here touches a live client, the network or the retry loop.</summary>
public class ApiErrorClassifierTests
{
    private static readonly int[] AllowedStatuses = [429, 500, 502, 503, 504];

    /// <summary>A body that would fool the text-only classifier on every marker.</summary>
    private const string MisleadingBody = " 503 UNAVAILABLE RESOURCE_EXHAUSTED";

    private static HttpRequestException WithStatus(int code, string message) =>
        new(message, null, (HttpStatusCode)code);

    private static HttpRequestException WithoutStatus(string message) => new(message);

    /// <summary>Test-local copy of the original <c>StudioState.IsTransientApiError</c> marker
    /// routine, used only as the monotonicity baseline: the production retry set must never
    /// grow beyond what this would already retry for the providers' own message formats.</summary>
    private static bool LegacyMarkers(string message) =>
        message.Contains(" 429") || message.Contains(" 500") ||
        message.Contains(" 502") || message.Contains(" 503") ||
        message.Contains(" 504") ||
        message.Contains("RESOURCE_EXHAUSTED") ||
        message.Contains("UNAVAILABLE");

    /// <summary>The exact formats thrown by GeminiImageClient and OpenAiImageClient.</summary>
    private static string ProviderMessage(string provider, int code, string body) =>
        provider switch
        {
            "gemini" => $"Gemini API {code}: {body}",
            "openai" => $"OpenAI API {code}: {body}",
            _ => throw new ArgumentOutOfRangeException(nameof(provider)),
        };

    // ---- Structured status is authoritative -------------------------------------------

    [Theory]
    [InlineData(429, "")]
    [InlineData(500, "")]
    [InlineData(502, "")]
    [InlineData(503, "")]
    [InlineData(504, "")]
    [InlineData(429, "request failed")]
    [InlineData(500, "request failed")]
    [InlineData(502, "request failed")]
    [InlineData(503, "request failed")]
    [InlineData(504, "request failed")]
    public void AllowedStatus_RetriesEvenWithoutMarkerText(int code, string message)
    {
        Assert.True(ApiErrorClassifier.IsTransient(WithStatus(code, message)));
    }

    [Theory]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public void AllowedStatus_RetriesInBothProviderFormats(int code)
    {
        Assert.True(ApiErrorClassifier.IsTransient(WithStatus(code, ProviderMessage("gemini", code, "x"))));
        Assert.True(ApiErrorClassifier.IsTransient(WithStatus(code, ProviderMessage("openai", code, "x"))));
    }

    /// <summary>The two rows the provider contract check flagged: a 400 whose body mentions
    /// "500x500" and a 403 whose body says UNAVAILABLE must not be re-sent.</summary>
    [Theory]
    [InlineData(400, "OpenAI API 400: size 500x500 rejected")]
    [InlineData(400, "Gemini API 400: size 500x500 rejected")]
    [InlineData(403, "OpenAI API 403: UNAVAILABLE")]
    [InlineData(403, "Gemini API 403: UNAVAILABLE")]
    public void NonTransientStatus_OriginalReproductions_DoNotRetry(int code, string message)
    {
        Assert.False(ApiErrorClassifier.IsTransient(WithStatus(code, message)));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(408)]
    [InlineData(409)]
    [InlineData(413)]
    [InlineData(422)]
    [InlineData(501)]
    [InlineData(505)]
    [InlineData(599)]
    public void NonTransientStatus_IgnoresMisleadingBody(int code)
    {
        Assert.False(ApiErrorClassifier.IsTransient(WithStatus(code, MisleadingBody)));
        Assert.False(ApiErrorClassifier.IsTransient(WithStatus(code, ProviderMessage("gemini", code, MisleadingBody))));
        Assert.False(ApiErrorClassifier.IsTransient(WithStatus(code, ProviderMessage("openai", code, MisleadingBody))));
    }

    [Fact]
    public void EveryOtherStatus_100To599_RefusesMisleadingBody()
    {
        var wronglyRetried = new List<string>();
        for (var code = 100; code <= 599; code++)
        {
            if (AllowedStatuses.Contains(code)) continue;
            foreach (var message in new[]
                     {
                         MisleadingBody,
                         ProviderMessage("gemini", code, MisleadingBody),
                         ProviderMessage("openai", code, MisleadingBody),
                     })
            {
                if (ApiErrorClassifier.IsTransient(WithStatus(code, message)))
                    wronglyRetried.Add($"{code}: \"{message}\"");
            }
        }
        Assert.True(wronglyRetried.Count == 0,
            $"{wronglyRetried.Count} non-transient statuses retried, e.g. " +
            string.Join("; ", wronglyRetried.Take(5)));
    }

    // ---- Status-less fallback: the legacy markers, unchanged ---------------------------

    [Theory]
    [InlineData("Gemini API 429: quota")]
    [InlineData("OpenAI API 500: oops")]
    [InlineData("Gemini API 502: bad gateway")]
    [InlineData("OpenAI API 503: overloaded")]
    [InlineData("Gemini API 504: gateway timeout")]
    [InlineData("quota RESOURCE_EXHAUSTED")]
    [InlineData("model UNAVAILABLE")]
    public void NoStatus_EachLegacyMarker_Retries(string message)
    {
        Assert.True(ApiErrorClassifier.IsTransient(WithoutStatus(message)));
    }

    [Theory]
    [InlineData("status=429")]                         // no leading space
    [InlineData("upstream failed (503)")]              // parenthesised, no leading space
    [InlineData("Gemini API 501: not implemented")]    // 5xx outside the set
    [InlineData("service unavailable")]                // lowercase marker
    [InlineData("A network error occurred.")]          // generic network failure
    public void NoStatus_NonMarkerText_DoesNotRetry(string message)
    {
        Assert.False(ApiErrorClassifier.IsTransient(WithoutStatus(message)));
    }

    // ---- Non-HTTP and wrapped exceptions never retry; nothing is unwrapped ------------

    public static TheoryData<Exception> NeverTransient() => new()
    {
        new OperationCanceledException(MisleadingBody),
        new TaskCanceledException(MisleadingBody),
        new TaskCanceledException("timed out", WithStatus(503, "Gemini API 503: busy")),
        new TimeoutException(MisleadingBody),
        new JsonException(MisleadingBody),
        new InvalidOperationException(MisleadingBody),
        new Exception("wrapper", WithStatus(503, "OpenAI API 503: busy")),
        new AggregateException(WithStatus(429, "Gemini API 429: quota")),
        new HttpRequestException("wrapper", WithStatus(503, "OpenAI API 503: busy")),
    };

    [Theory]
    [MemberData(nameof(NeverTransient))]
    public void NonHttpOrWrapped_NeverRetries(Exception ex)
    {
        Assert.False(ApiErrorClassifier.IsTransient(ex));
    }

    // ---- Monotonicity: the retry set never expands beyond the legacy markers ----------

    public static TheoryData<int, string> StatusesByProvider()
    {
        var data = new TheoryData<int, string>();
        for (var code = 100; code <= 599; code++)
        {
            data.Add(code, "gemini");
            data.Add(code, "openai");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(StatusesByProvider))]
    public void ProviderFormat_NeverRetriesWhatLegacyMarkersWouldNot(int code, string provider)
    {
        foreach (var body in new[] { "", "synthetic body", "size 500x500 rejected", MisleadingBody })
        {
            var message = ProviderMessage(provider, code, body);
            if (ApiErrorClassifier.IsTransient(WithStatus(code, message)))
                Assert.True(LegacyMarkers(message),
                    $"retried {code} \"{message}\", which the legacy markers would not");
        }
    }
}
