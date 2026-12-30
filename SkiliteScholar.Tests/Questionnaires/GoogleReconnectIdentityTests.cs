using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    [Theory]
    [InlineData("original@example.invalid", true)]
    [InlineData("different@example.invalid", false)]
    [InlineData(null, false)]
    public async Task ReconnectRetainsPreviousRefreshOnlyForIndependentlyConfirmedSameAccount(string? verifiedEmail, bool retainsRefresh)
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900186");
        var owner = h.CurrentUser.ResearcherId!.Value;
        await h.CredStore.SaveSecretAsync(owner, "google-oauth-token-v1", ReconnectSeed(h));
        using var loopback = new HttpClient(); Task<HttpResponseMessage>? callback = null;
        using var http = new HttpClient(new MockHttpHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Post
            ? JsonResponse(new { access_token = "new-synthetic-access", expires_in = 3600 })
            : verifiedEmail is null ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : JsonResponse(new { email = verifiedEmail }))));
        var oauth = new GoogleOAuthService(new GoogleOAuthOptions { ClientId = "synthetic-desktop-client", SignInTimeout = TimeSpan.FromSeconds(15) },
            h.CurrentUser, h.CredStore, http, h.Clock, NullLogger<GoogleOAuthService>.Instance,
            url => { callback = loopback.GetAsync(SyntheticCallback(url)); return Task.CompletedTask; });
        var result = await oauth.SignInAsync(GoogleScopeSelection.FormsReadOnly);
        using var callbackResponse = await callback!;
        Assert.True(result.Succeeded, result.ErrorMessage);
        using var saved = JsonDocument.Parse((await h.CredStore.TryReadSecretAsync(owner, "google-oauth-token-v1"))!);
        var refresh = saved.RootElement.GetProperty("refreshToken").GetString();
        Assert.Equal(retainsRefresh ? "original-synthetic-refresh" : null, refresh);
        Assert.Equal(verifiedEmail, result.ConnectedEmail);
    }

    [Fact]
    public async Task CancellingIdentityReadbackPreservesPreviouslyProtectedCredential()
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900187");
        var owner = h.CurrentUser.ResearcherId!.Value; var seed = ReconnectSeed(h);
        await h.CredStore.SaveSecretAsync(owner, "google-oauth-token-v1", seed);
        using var cancellation = new CancellationTokenSource();
        using var loopback = new HttpClient(); Task<HttpResponseMessage>? callback = null;
        using var http = new HttpClient(new MockHttpHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(JsonResponse(new { access_token = "new-synthetic-access", expires_in = 3600 }));
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(cancellation.Token);
        }));
        var oauth = new GoogleOAuthService(new GoogleOAuthOptions { ClientId = "synthetic-desktop-client", SignInTimeout = TimeSpan.FromSeconds(15) },
            h.CurrentUser, h.CredStore, http, h.Clock, NullLogger<GoogleOAuthService>.Instance,
            url => { callback = loopback.GetAsync(SyntheticCallback(url)); return Task.CompletedTask; });
        var result = await oauth.SignInAsync(GoogleScopeSelection.FormsReadOnly, cancellation.Token);
        using var callbackResponse = await callback!;
        Assert.False(result.Succeeded);
        Assert.Contains("cancel", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(seed, await h.CredStore.TryReadSecretAsync(owner, "google-oauth-token-v1"));
    }

    private static byte[] ReconnectSeed(Phase2Harness h) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        accessToken = "original-synthetic-access", refreshToken = "original-synthetic-refresh",
        expiresUtc = h.Clock.GetUtcNow().UtcDateTime.AddHours(1), connectedEmail = "original@example.invalid",
        grantedScopes = GoogleOAuthScopes.BuildScopeList(GoogleScopeSelection.FormsReadOnly)
    });

    private static string SyntheticCallback(string authorizationUrl)
    {
        var query = new Uri(authorizationUrl).Query.TrimStart('?').Split('&')
            .Select(part => part.Split('=', 2)).ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]));
        return query["redirect_uri"] + "?code=synthetic-code&state=" + Uri.EscapeDataString(query["state"]);
    }
}
