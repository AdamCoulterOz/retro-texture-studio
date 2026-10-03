using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace TextureStudio.Core.Generation;

/// <summary>Requests that run against a user's ChatGPT plan instead of an API key: the
/// Responses API with the preview's constraints (developers.openai.com/siwc/
/// token-sharing-open-source/preview-limitations) — <c>store: false</c>,
/// <c>stream: true</c>, input as an array, no temperature/top_p/max_output_tokens, no
/// system-role items, and no hosted tools. Image generation is one of the excluded tools,
/// so this is text out (images may go IN, as input_image parts) — the shape the sprite
/// organising and naming assists need.</summary>
public sealed class ChatGptPlanClient(HttpClient http)
{
    private const string BaseUrl = "https://api.openai.com/v1";

    /// <summary>The error code OpenAI returns when the user's weekly cap for this app is spent.</summary>
    public const string UsageLimitCode = "subscription_sharing_usage_limit_exceeded";

    public sealed record PlanModel(string Slug, string DisplayName);

    public async Task<IReadOnlyList<PlanModel>> ListModelsAsync(string accessToken, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"ChatGPT plan models {(int)response.StatusCode}: {Truncate(body)}");
        }
        return ParseModels(body);
    }

    /// <summary>The plan's model list. The plan endpoint returns <c>models</c> with
    /// <c>slug</c>/<c>display_name</c>/<c>visibility</c>; only <c>visibility: list</c> entries
    /// are user-facing. A standard API <c>data</c> list is accepted too, ids as slugs.</summary>
    public static IReadOnlyList<PlanModel> ParseModels(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var result = new List<PlanModel>();
        if (root.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in models.EnumerateArray())
            {
                if (m.TryGetProperty("visibility", out var v) && v.GetString() != "list")
                {
                    continue;
                }
                var slug = m.TryGetProperty("slug", out var s) ? s.GetString() : null;
                if (slug is { Length: > 0 })
                {
                    var display = m.TryGetProperty("display_name", out var d) ? d.GetString() : null;
                    result.Add(new PlanModel(slug, display is { Length: > 0 } ? display : slug));
                }
            }
        }
        else if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in data.EnumerateArray())
            {
                if (m.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } slug)
                {
                    result.Add(new PlanModel(slug, slug));
                }
            }
        }
        return result;
    }

    /// <summary>One text answer from the plan. <paramref name="instructions"/> is the
    /// developer guidance (system-role items are rejected by the plan); <paramref name="images"/>
    /// are PNGs sent as input_image parts beside the text.</summary>
    public async Task<string> RespondAsync(
        string accessToken, string model, string instructions, string userText,
        IReadOnlyList<byte[]>? images = null, CancellationToken ct = default)
    {
        var content = new List<object> { new { type = "input_text", text = userText } };
        foreach (var png in images ?? [])
        {
            content.Add(new { type = "input_image", image_url = "data:image/png;base64," + Convert.ToBase64String(png) });
        }
        var payload = new
        {
            model,
            instructions,
            input = new object[] { new { role = "user", content } },
            store = false,
            stream = true,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/responses");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(DescribeHttpError((int)response.StatusCode, body));
        }
        return ReadStream(body);
    }

    /// <summary>Assemble the answer from a Responses SSE stream: output_text deltas in
    /// order, or the done text when no deltas came. A <c>response.failed</c> or
    /// <c>error</c> event throws with the provider's code and message — including the
    /// usage-cap code, which is the user's weekly limit, not a bug.</summary>
    public static string ReadStream(string sse)
    {
        var text = new StringBuilder();
        string? doneText = null;
        foreach (var line in sse.Split('\n'))
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }
            var data = line[5..].Trim();
            if (data.Length == 0 || data == "[DONE]")
            {
                continue;
            }
            using var doc = JsonDocument.Parse(data);
            var ev = doc.RootElement;
            var type = ev.TryGetProperty("type", out var t) ? t.GetString() : null;
            switch (type)
            {
                case "response.output_text.delta":
                    text.Append(ev.GetProperty("delta").GetString());
                    break;
                case "response.output_text.done":
                    doneText ??= ev.TryGetProperty("text", out var dt) ? dt.GetString() : null;
                    break;
                case "response.failed":
                    var err = ev.TryGetProperty("response", out var resp) &&
                              resp.TryGetProperty("error", out var re) ? re : default;
                    throw new InvalidOperationException(DescribeError(err));
                case "error":
                    throw new InvalidOperationException(DescribeError(
                        ev.TryGetProperty("error", out var ee) ? ee : ev));
            }
        }
        return text.Length > 0 ? text.ToString() : doneText ?? "";
    }

    private static string DescribeHttpError(int status, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                return $"ChatGPT plan {status}: {DescribeError(err)}";
            }
        }
        catch (JsonException)
        {
        }
        return $"ChatGPT plan {status}: {Truncate(body)}";
    }

    private static string DescribeError(JsonElement err)
    {
        if (err.ValueKind != JsonValueKind.Object)
        {
            return "the request failed with no error detail";
        }
        var code = err.TryGetProperty("code", out var c) ? c.GetString() : null;
        var message = err.TryGetProperty("message", out var m) ? m.GetString() : null;
        if (code == UsageLimitCode)
        {
            return "your ChatGPT plan's usage limit for this app is reached — raise the " +
                   "weekly cap in ChatGPT's settings or wait for it to reset";
        }
        return string.Join(": ", new[] { code, message }.Where(x => x is { Length: > 0 }))
            is { Length: > 0 } described ? described : "the request failed";
    }

    private static string Truncate(string s) => s.Length <= 300 ? s : s[..300];
}
