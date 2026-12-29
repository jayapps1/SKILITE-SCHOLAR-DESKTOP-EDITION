using System.Net;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Infrastructure.Questionnaires;
using SkiliteScholar.Infrastructure.Auth;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task GoogleCredentialRefreshUsesRealDpapiPersistenceWithoutPlaintextOnDisk()
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900094");
        var owner = h.CurrentUser.ResearcherId!.Value; var seed = await SeedOAuthRecoveryCredential(h);
        var protectedStore = new DpapiCredentialStore(h.Scope.Paths);
        await protectedStore.SaveSecretAsync(owner, "google-oauth-token-v1", seed);
        using var http = new HttpClient(new MockHttpHandler((_, _) => Task.FromResult(JsonResponse(new
        { access_token = "fresh-synthetic-access", expires_in = 3600 }))));
        var oauth = new GoogleOAuthService(new GoogleOAuthOptions { ClientId = "test-desktop-client.apps.googleusercontent.com" },
            h.CurrentUser, protectedStore, http, h.Clock, NullLogger<GoogleOAuthService>.Instance);
        Assert.Equal("fresh-synthetic-access", await oauth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly));
        var decrypted = await protectedStore.TryReadSecretAsync(owner, "google-oauth-token-v1");
        Assert.Contains("fresh-synthetic-access", System.Text.Encoding.UTF8.GetString(decrypted!));
        var files = Directory.GetFiles(h.Scope.Paths.RootDirectory, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var raw = System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file));
            Assert.DoesNotContain("synthetic-refresh-secret", raw); Assert.DoesNotContain("fresh-synthetic-access", raw);
        }
    }

    [Fact]
    public async Task RevokedRefreshIsRejectedWithoutExposingProviderBodyOrReplacingProtectedCredential()
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900091");
        var owner = h.CurrentUser.ResearcherId!.Value;
        var saved = await SeedOAuthRecoveryCredential(h);
        using var http = new HttpClient(new MockHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        { Content = new StringContent("private-provider-body synthetic-refresh-secret") })));
        var oauth = RecoveryOAuth(h, http);
        var error = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => oauth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly));
        Assert.Contains("reconnect", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private-provider-body", error.ToString());
        Assert.DoesNotContain("synthetic-refresh-secret", error.ToString());
        Assert.Equal(saved, await h.CredStore.TryReadSecretAsync(owner, "google-oauth-token-v1"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisconnectClearsOnlyCapturedProfileEvenWhenRemoteRevocationFails(bool cancelled)
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900092");
        var owner = h.CurrentUser.ResearcherId!.Value; await SeedOAuthRecoveryCredential(h);
        var unrelatedOwner = Guid.NewGuid(); var unrelated = new byte[] { 4, 8, 15, 16 };
        await h.CredStore.SaveSecretAsync(unrelatedOwner, "google-oauth-token-v1", unrelated);
        using var http = new HttpClient(new MockHttpHandler((_, _) => cancelled
            ? Task.FromException<HttpResponseMessage>(new OperationCanceledException())
            : Task.FromException<HttpResponseMessage>(new HttpRequestException("synthetic offline"))));
        await RecoveryOAuth(h, http).DisconnectAndRevokeAsync();
        Assert.Null(await h.CredStore.TryReadSecretAsync(owner, "google-oauth-token-v1"));
        Assert.Equal(unrelated, await h.CredStore.TryReadSecretAsync(unrelatedOwner, "google-oauth-token-v1"));
    }

    [Fact]
    public async Task RefreshScopeReductionDoesNotReturnTokenForLostPermission()
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900093"); await SeedOAuthRecoveryCredential(h);
        using var http = new HttpClient(new MockHttpHandler((_, _) => Task.FromResult(JsonResponse(new
        { access_token = "reduced-synthetic-access", expires_in = 3600, scope = GoogleOAuthScopes.FormsBodyReadOnly }))));
        var oauth = RecoveryOAuth(h, http);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => oauth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly));
        Assert.False((await oauth.GetConnectionStatusAsync()).IsFormsAuthorized);
    }

    private static GoogleOAuthService RecoveryOAuth(Phase2Harness h, HttpClient http) => new(
        new GoogleOAuthOptions { ClientId = "test-desktop-client.apps.googleusercontent.com" },
        h.CurrentUser, h.CredStore, http, h.Clock, NullLogger<GoogleOAuthService>.Instance);

    private static async Task<byte[]> SeedOAuthRecoveryCredential(Phase2Harness h)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            accessToken = "expired-synthetic-access", refreshToken = "synthetic-refresh-secret",
            expiresUtc = h.Clock.GetUtcNow().UtcDateTime.AddMinutes(-2), connectedEmail = "fixture@example.invalid",
            grantedScopes = new[] { GoogleOAuthScopes.FormsBodyReadOnly, GoogleOAuthScopes.FormsResponsesReadOnly }
        });
        await h.CredStore.SaveSecretAsync(h.CurrentUser.ResearcherId!.Value, "google-oauth-token-v1", bytes);
        return bytes;
    }
}
