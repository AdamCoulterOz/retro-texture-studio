using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TextureStudio.Core.Generation;

/// <summary>"Sign in with ChatGPT" for plan usage: OAuth 2.0 authorization code + PKCE,
/// public client (no secret), per OpenAI's open-source flow
/// (developers.openai.com/siwc/token-sharing-open-source/sign-in).
///
/// Everything here is pure or takes the HttpClient it uses, so the protocol is testable
/// without a browser. The app owns storage and the browser hand-off.
///
/// Two protocol rules shape the app around this:
/// - The redirect must be <c>http://127.0.0.1:{port}/auth/callback</c> — scheme, host and
///   path fixed, only the port may vary, and <c>localhost</c> is not accepted. So sign-in is
///   offered only when the studio itself is served from 127.0.0.1 at the root, where the
///   callback lands back in the app (<see cref="RedirectFor"/> returns null elsewhere).
/// - The first sign-in registers this app with <c>client_id=dynamic_agent_client</c>; the
///   callback returns the issued client id, which every later sign-in and refresh reuses.</summary>
public static class ChatGptPlanAuth
{
    public const string AuthorizeEndpoint = "https://auth.openai.com/api/accounts/authorize";
    public const string TokenEndpoint = "https://auth.openai.com/api/accounts/oauth/token";
    public const string Resource = "https://api.openai.com/v1";
    public const string Scope = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";
    public const string DynamicClientId = "dynamic_agent_client";
    public const string CallbackPath = "/auth/callback";
    /// <summary>The redirect for a studio served at <paramref name="baseUri"/>, or null when
    /// sign-in cannot complete there: only a studio on <c>http://127.0.0.1</c> at the root
    /// can receive the callback, and it does so on its own port.</summary>
    public static string? RedirectFor(Uri baseUri) =>
        baseUri.Scheme == "http" && baseUri.Host == "127.0.0.1" && baseUri.AbsolutePath == "/"
            ? $"http://127.0.0.1:{baseUri.Port}{CallbackPath}"
            : null;

    /// <summary>One sign-in attempt's secrets. Fresh per attempt; never reused.</summary>
    public sealed record PendingSignIn(
        string State, string Nonce, string CodeVerifier, string RedirectUri, string ClientId);

    public static PendingSignIn NewPending(string redirectUri, string? issuedClientId) => new(
        RandomToken(32), RandomToken(32), RandomToken(48), redirectUri,
        issuedClientId ?? DynamicClientId);

    /// <summary>RFC 7636 S256: base64url(SHA-256(ASCII verifier)), no padding.</summary>
    public static string CodeChallenge(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string BuildAuthorizeUrl(PendingSignIn pending, string hostId, string agentName)
    {
        var query = new List<(string, string)>
        {
            ("client_id", pending.ClientId),
            ("response_type", "code"),
            ("redirect_uri", pending.RedirectUri),
            ("scope", Scope),
            ("resource", Resource),
            ("state", pending.State),
            ("nonce", pending.Nonce),
            ("code_challenge", CodeChallenge(pending.CodeVerifier)),
            ("code_challenge_method", "S256"),
            ("ext_agent_host_id", hostId),
        };
        if (pending.ClientId == DynamicClientId)
        {
            query.Add(("agent_name_hint", agentName)); // first registration only
        }
        return AuthorizeEndpoint + "?" + string.Join("&",
            query.Select(q => $"{Uri.EscapeDataString(q.Item1)}={Uri.EscapeDataString(q.Item2)}"));
    }

    /// <summary>What the callback carried, after checking it belongs to this attempt.</summary>
    public sealed record CallbackResult(string Code, string ClientId);

    /// <summary>Validate a callback URL against its attempt. Throws with a readable message
    /// on any mismatch — a wrong state is someone else's sign-in, not ours to finish.</summary>
    public static CallbackResult ParseCallback(string callbackUrl, PendingSignIn pending)
    {
        if (!Uri.TryCreate(callbackUrl.Trim(), UriKind.Absolute, out var uri))
        {
            throw new FormatException("The sign-in callback address is not a URL.");
        }
        var q = ParseQuery(uri.Query);
        if (q.TryGetValue("error", out var error))
        {
            var detail = q.GetValueOrDefault("error_description");
            throw new InvalidOperationException(
                $"ChatGPT sign-in was refused: {error}" + (detail is null ? "" : $" — {detail}"));
        }
        if (q.GetValueOrDefault("state") != pending.State)
        {
            throw new InvalidOperationException(
                "This callback belongs to a different sign-in attempt. Start sign-in again.");
        }
        if (q.GetValueOrDefault("code") is not { Length: > 0 } code)
        {
            throw new InvalidOperationException("The callback carries no authorization code.");
        }
        var clientId = q.GetValueOrDefault("client_id") ?? pending.ClientId;
        if (clientId == DynamicClientId)
        {
            throw new InvalidOperationException(
                "OpenAI did not return an issued client id for this first sign-in, so it " +
                "cannot be refreshed or repeated. Start sign-in again.");
        }
        return new CallbackResult(code, clientId);
    }

    /// <summary>A signed-in plan credential. Persisted by the app; the refresh token rotates
    /// on every refresh and must be replaced together with the access token.</summary>
    public sealed record Credentials
    {
        public required string ClientId { get; init; }
        public required string AccessToken { get; init; }
        public required string RefreshToken { get; init; }
        public required DateTimeOffset ExpiresAt { get; init; }
        public string Scope { get; init; } = "";
        public string AccountId { get; init; } = "";
        public string? Email { get; init; }
        public string? Name { get; init; }

        [JsonIgnore]
        public bool CanUsePlan => Scope.Split(' ').Contains("chatgpt.tokens.use.direct");

        public bool ExpiresWithin(TimeSpan margin, DateTimeOffset now) => ExpiresAt - now <= margin;
    }

    public static Task<Credentials> ExchangeCodeAsync(
        HttpClient http, CallbackResult callback, PendingSignIn pending, CancellationToken ct = default) =>
        TokenRequestAsync(http, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = callback.ClientId,
            ["code"] = callback.Code,
            ["code_verifier"] = pending.CodeVerifier,
            ["redirect_uri"] = pending.RedirectUri,
            ["resource"] = Resource,
        }, callback.ClientId, pending.Nonce, previous: null, ct);

    public static Task<Credentials> RefreshAsync(
        HttpClient http, Credentials current, CancellationToken ct = default) =>
        TokenRequestAsync(http, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = current.ClientId,
            ["refresh_token"] = current.RefreshToken,
            ["resource"] = Resource,
        }, current.ClientId, expectedNonce: null, previous: current, ct);

    private static async Task<Credentials> TokenRequestAsync(
        HttpClient http, Dictionary<string, string> form, string clientId,
        string? expectedNonce, Credentials? previous, CancellationToken ct)
    {
        using var response = await http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"ChatGPT token request failed ({(int)response.StatusCode}): {Truncate(body)}");
        }
        return ParseTokenResponse(body, clientId, expectedNonce, previous, DateTimeOffset.UtcNow);
    }

    /// <summary>Turn a token response into credentials. Identity comes from the ID token;
    /// a refresh may omit one, in which case the previous identity carries over.
    ///
    /// The ID token's claims are checked (issuer host, audience, expiry, nonce) but its
    /// signature is NOT verified: the token came straight from OpenAI's token endpoint over
    /// TLS in this same request, which OIDC Core 3.1.3.7 allows in place of a signature
    /// check for the code flow, and browser .NET has no RSA verify without a JS bridge.</summary>
    public static Credentials ParseTokenResponse(
        string json, string clientId, string? expectedNonce, Credentials? previous, DateTimeOffset now)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var access = root.GetProperty("access_token").GetString()
                     ?? throw new InvalidOperationException("Token response has no access_token.");
        var refresh = root.TryGetProperty("refresh_token", out var r) ? r.GetString() : null;
        refresh ??= previous?.RefreshToken
                    ?? throw new InvalidOperationException("Token response has no refresh_token.");
        var expiresIn = root.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600;
        var scope = root.TryGetProperty("scope", out var s) ? s.GetString() ?? "" : previous?.Scope ?? "";

        string accountId = previous?.AccountId ?? "", email = previous?.Email ?? "", name = previous?.Name ?? "";
        if (root.TryGetProperty("id_token", out var idt) && idt.GetString() is { Length: > 0 } idToken)
        {
            var claims = ReadJwtPayload(idToken);
            var iss = claims.TryGetProperty("iss", out var i) ? i.GetString() : null;
            if (iss is null || !Uri.TryCreate(iss, UriKind.Absolute, out var issUri) ||
                issUri.Host != "auth.openai.com")
            {
                throw new InvalidOperationException($"ID token issuer is not OpenAI ({iss}).");
            }
            if (!AudienceContains(claims, clientId))
            {
                throw new InvalidOperationException("ID token was not issued to this app.");
            }
            if (claims.TryGetProperty("exp", out var exp) &&
                DateTimeOffset.FromUnixTimeSeconds(exp.GetInt64()) < now.AddMinutes(-5))
            {
                throw new InvalidOperationException("ID token has expired.");
            }
            if (expectedNonce is not null &&
                (!claims.TryGetProperty("nonce", out var n) || n.GetString() != expectedNonce))
            {
                throw new InvalidOperationException("ID token nonce does not match this sign-in.");
            }
            accountId = claims.TryGetProperty("sub", out var sub) ? sub.GetString() ?? "" : "";
            email = claims.TryGetProperty("email", out var em) ? em.GetString() ?? "" : "";
            name = claims.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
        }
        return new Credentials
        {
            ClientId = clientId,
            AccessToken = access,
            RefreshToken = refresh,
            ExpiresAt = now.AddSeconds(expiresIn),
            Scope = scope,
            AccountId = accountId,
            Email = email.Length > 0 ? email : null,
            Name = name.Length > 0 ? name : null,
        };
    }

    private static bool AudienceContains(JsonElement claims, string clientId)
    {
        if (!claims.TryGetProperty("aud", out var aud))
        {
            return false;
        }
        return aud.ValueKind == JsonValueKind.Array
            ? aud.EnumerateArray().Any(a => a.GetString() == clientId)
            : aud.GetString() == clientId;
    }

    private static JsonElement ReadJwtPayload(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2)
        {
            throw new InvalidOperationException("ID token is not a JWT.");
        }
        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
        return doc.RootElement.Clone();
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>();
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            result[Uri.UnescapeDataString(kv[0].Replace('+', ' '))] =
                kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
        }
        return result;
    }

    private static string RandomToken(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Truncate(string s) => s.Length <= 300 ? s : s[..300];
}
