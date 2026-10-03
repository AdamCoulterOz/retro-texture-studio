using System.Text;
using TextureStudio.Core.Generation;

namespace TextureStudio.Core.Tests;

public class ChatGptPlanTests
{
    private static ChatGptPlanAuth.PendingSignIn Pending(string clientId = ChatGptPlanAuth.DynamicClientId) =>
        new("state-1", "nonce-1", "verifier-1", "http://127.0.0.1:5613/auth/callback", clientId);

    /// <summary>RFC 7636 Appendix B's own example, so the S256 challenge is right by the spec,
    /// not by agreement with itself.</summary>
    [Fact]
    public void CodeChallenge_MatchesRfc7636()
    {
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            ChatGptPlanAuth.CodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    /// <summary>OpenAI accepts only http://127.0.0.1:{port}/auth/callback, so sign-in exists
    /// only for a studio served from there at the root — never localhost, never Pages.</summary>
    [Theory]
    [InlineData("http://127.0.0.1:5613/", "http://127.0.0.1:5613/auth/callback")]
    [InlineData("http://localhost:5613/", null)]
    [InlineData("https://adamcoulteroz.github.io/retro-texture-studio/", null)]
    [InlineData("http://127.0.0.1:5613/sub/", null)]
    public void RedirectFor_OnlyOnLoopbackIp(string baseUri, string? expected)
    {
        Assert.Equal(expected, ChatGptPlanAuth.RedirectFor(new Uri(baseUri)));
    }

    [Fact]
    public void AuthorizeUrl_CarriesThePlanScopeAndRegistersOnlyOnce()
    {
        var first = ChatGptPlanAuth.BuildAuthorizeUrl(Pending(), "urn:uuid:h", "Retro Texture Studio");
        Assert.StartsWith(ChatGptPlanAuth.AuthorizeEndpoint + "?", first);
        Assert.Contains("client_id=dynamic_agent_client", first);
        Assert.Contains("chatgpt.tokens.use.direct", Uri.UnescapeDataString(first));
        Assert.Contains("code_challenge_method=S256", first);
        Assert.Contains("ext_agent_host_id=urn%3Auuid%3Ah", first);
        Assert.Contains("agent_name_hint=", first);

        // A later sign-in reuses the issued client and does not re-register.
        var again = ChatGptPlanAuth.BuildAuthorizeUrl(Pending("oaiapp_1"), "urn:uuid:h", "x");
        Assert.Contains("client_id=oaiapp_1", again);
        Assert.DoesNotContain("agent_name_hint", again);
    }

    [Fact]
    public void Callback_TakesTheIssuedClientAndRejectsAnotherAttempt()
    {
        var ok = ChatGptPlanAuth.ParseCallback(
            "http://127.0.0.1:5613/auth/callback?code=abc&state=state-1&client_id=oaiapp_9", Pending());
        Assert.Equal(("abc", "oaiapp_9"), (ok.Code, ok.ClientId));

        Assert.Throws<InvalidOperationException>(() => ChatGptPlanAuth.ParseCallback(
            "http://127.0.0.1:5613/auth/callback?code=abc&state=other&client_id=oaiapp_9", Pending()));
        // A first registration that came back without an issued client cannot be reused.
        Assert.Throws<InvalidOperationException>(() => ChatGptPlanAuth.ParseCallback(
            "http://127.0.0.1:5613/auth/callback?code=abc&state=state-1", Pending()));
        var refused = Assert.Throws<InvalidOperationException>(() => ChatGptPlanAuth.ParseCallback(
            "http://127.0.0.1:5613/auth/callback?error=access_denied&error_description=no", Pending()));
        Assert.Contains("access_denied", refused.Message);
    }

    private static string Jwt(object payload) =>
        "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(payload)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig";

    [Fact]
    public void TokenResponse_ChecksTheIdTokenClaims()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var good = Jwt(new { iss = "https://auth.openai.com", aud = "oaiapp_9", exp = 1_800_003_600,
                             nonce = "nonce-1", sub = "user-7", email = "a@b.c" });
        var body = $$"""{"access_token":"at","refresh_token":"rt","expires_in":3600,"scope":"openid chatgpt.tokens.use.direct","id_token":"{{good}}"}""";
        var creds = ChatGptPlanAuth.ParseTokenResponse(body, "oaiapp_9", "nonce-1", null, now);
        Assert.Equal(("at", "rt", "user-7", "a@b.c"), (creds.AccessToken, creds.RefreshToken, creds.AccountId, creds.Email));
        Assert.True(creds.CanUsePlan);
        Assert.Equal(now.AddSeconds(3600), creds.ExpiresAt);

        var wrongNonce = body.Replace(good, Jwt(new { iss = "https://auth.openai.com", aud = "oaiapp_9", nonce = "x" }));
        Assert.Throws<InvalidOperationException>(() =>
            ChatGptPlanAuth.ParseTokenResponse(wrongNonce, "oaiapp_9", "nonce-1", null, now));
        var wrongIssuer = body.Replace(good, Jwt(new { iss = "https://evil.example", aud = "oaiapp_9", nonce = "nonce-1" }));
        Assert.Throws<InvalidOperationException>(() =>
            ChatGptPlanAuth.ParseTokenResponse(wrongIssuer, "oaiapp_9", "nonce-1", null, now));
    }

    /// <summary>A refresh may omit the ID token and even the refresh token; identity and the
    /// still-valid refresh token carry over instead of being lost.</summary>
    [Fact]
    public void Refresh_KeepsIdentityWhenTheResponseOmitsIt()
    {
        var previous = new ChatGptPlanAuth.Credentials
        {
            ClientId = "oaiapp_9", AccessToken = "old", RefreshToken = "rt-old",
            ExpiresAt = DateTimeOffset.UnixEpoch, Scope = "chatgpt.tokens.use.direct",
            AccountId = "user-7", Email = "a@b.c",
        };
        var creds = ChatGptPlanAuth.ParseTokenResponse(
            """{"access_token":"new","expires_in":60}""", "oaiapp_9", null, previous, DateTimeOffset.UnixEpoch);
        Assert.Equal(("new", "rt-old", "user-7", "a@b.c"), (creds.AccessToken, creds.RefreshToken, creds.AccountId, creds.Email));
        Assert.True(creds.CanUsePlan);
    }

    [Fact]
    public void Stream_AssemblesDeltasAndSurfacesTheUsageCap()
    {
        const string ok = "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"rea\"}\n\n" +
                          "data: {\"type\":\"response.output_text.delta\",\"delta\":\"dy\"}\n\ndata: [DONE]\n";
        Assert.Equal("ready", ChatGptPlanClient.ReadStream(ok));

        const string capped = "data: {\"type\":\"response.failed\",\"response\":{\"error\":{\"code\":\"subscription_sharing_usage_limit_exceeded\",\"message\":\"cap\"}}}\n";
        var ex = Assert.Throws<InvalidOperationException>(() => ChatGptPlanClient.ReadStream(capped));
        Assert.Contains("usage limit", ex.Message);
    }

    [Fact]
    public void Models_ListOnlyUserFacingEntries()
    {
        var models = ChatGptPlanClient.ParseModels(
            """{"models":[{"slug":"a","display_name":"A","visibility":"list"},{"slug":"b","visibility":"hide"}]}""");
        Assert.Equal("a", Assert.Single(models).Slug);
    }
}
