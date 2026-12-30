using System.Net;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    [Theory]
    [InlineData(GoogleResourceKind.Form, "application/vnd.google-apps.form")]
    [InlineData(GoogleResourceKind.Spreadsheet, "application/vnd.google-apps.spreadsheet")]
    public async Task DiscoveryUsesExistingPerFileGrantPaginatesAndReturnsOnlyRequestedResources(GoogleResourceKind kind, string mime)
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900181");
        var ws = await h.Workspaces.CreateAsync(new("Synthetic discovery fixture", null, ResearchMode.Manual));
        var oauth = new DiscoveryOAuth(); var requests = 0;
        using var http = new HttpClient(new MockHttpHandler((request, _) =>
        {
            requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("www.googleapis.com", request.RequestUri!.Host);
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            Assert.Contains("trashed = false", query); Assert.Contains(mime, query);
            Assert.Contains("files(id,name,mimeType)", query);
            return Task.FromResult(JsonResponse(new
            {
                nextPageToken = requests == 1 ? "second-page" : null,
                files = new[]
                {
                    new { id = "synthetic_resource_001", name = "Research instrument", mimeType = mime },
                    new { id = requests == 1 ? "invalid/id" : "synthetic_resource_002", name = "Second instrument", mimeType = mime },
                    new { id = "synthetic_wrong_kind", name = "Unrelated file", mimeType = "application/pdf" }
                }
            }));
        }));
        var result = await DiscoveryService(h, http, oauth).FindResourcesAsync(ws.Id, kind);
        Assert.True(result.IsComplete); Assert.Equal(2, requests); Assert.Equal(2, result.Resources.Count);
        Assert.All(result.Resources, r => Assert.Equal(kind, r.Kind));
        Assert.All(result.Resources, r => Assert.StartsWith("https://docs.google.com/", r.ImportLink));
        Assert.All(oauth.Requests, s => Assert.Equal(GoogleScopeSelection.AppCreatedFiles, s));
        Assert.Contains("Other files may not appear", result.Message);
    }

    [Fact]
    public async Task ReadOnlyDiscoveryFallsBackToLinksWithoutHttpOrNewConsent()
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900182");
        var ws = await h.Workspaces.CreateAsync(new("Synthetic discovery fixture", null, ResearchMode.Manual));
        var oauth = new DiscoveryOAuth { HasPerFileGrant = false };
        using var http = new HttpClient(new MockHttpHandler((_, _) => throw new InvalidOperationException("No listing is authorized")));
        var result = await DiscoveryService(h, http, oauth).FindResourcesAsync(ws.Id, GoogleResourceKind.Form);
        Assert.Empty(result.Resources); Assert.False(result.IsComplete); Assert.Empty(oauth.Requests);
        Assert.Contains("Paste", result.Message);
    }

    [Fact]
    public async Task ChangedGoogleAccountDiscardsAllDiscoveredMetadata()
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900183");
        var ws = await h.Workspaces.CreateAsync(new("Synthetic discovery fixture", null, ResearchMode.Manual));
        var oauth = new DiscoveryOAuth();
        using var http = new HttpClient(new MockHttpHandler((_, _) =>
        {
            oauth.Email = "second-synthetic@example.invalid";
            return Task.FromResult(JsonResponse(new { files = new[] { new { id = "synthetic_resource_001", name = "Private first account title", mimeType = "application/vnd.google-apps.form" } } }));
        }));
        var error = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => DiscoveryService(h, http, oauth).FindResourcesAsync(ws.Id, GoogleResourceKind.Form));
        Assert.DoesNotContain("Private first account title", error.Message);
    }

    [Fact]
    public async Task RepeatedPageTokensProduceBoundedExplicitlyPartialList()
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900184");
        var ws = await h.Workspaces.CreateAsync(new("Synthetic discovery fixture", null, ResearchMode.Manual));
        var count = 0;
        using var http = new HttpClient(new MockHttpHandler((_, _) =>
        { count++; return Task.FromResult(JsonResponse(new { files = Array.Empty<object>(), nextPageToken = "repeated" })); }));
        var result = await DiscoveryService(h, http, new DiscoveryOAuth()).FindResourcesAsync(ws.Id, GoogleResourceKind.Form);
        Assert.Equal(2, count); Assert.False(result.IsComplete); Assert.Contains("Partial", result.Message);
    }

    [Fact]
    public async Task ResearcherSwitchDuringFinalOwnershipReadDiscardsResourceMetadata()
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900188");
        var ws = await h.Workspaces.CreateAsync(new("Synthetic discovery fixture", null, ResearchMode.Manual));
        var guarded = DispatchProxy.Create<IWorkspaceService, DiscoveryOwnershipProxy>();
        var proxy = (DiscoveryOwnershipProxy)(object)guarded;
        proxy.Target = h.Workspaces; proxy.AfterFinalRead = h.CurrentUser.Clear;
        using var http = new HttpClient(new MockHttpHandler((_, _) => Task.FromResult(JsonResponse(new
        { files = new[] { new { id = "synthetic_resource_001", name = "Private previous researcher title", mimeType = "application/vnd.google-apps.form" } } }))));
        var service = new GoogleFormsAndSheetsService(h.Scope.ContextFactory, h.CurrentUser, guarded, new DiscoveryOAuth(), h.MemoryCache,
            http, h.Clock, NullLogger<GoogleFormsAndSheetsService>.Instance, directGoogleOptions: new GoogleOAuthOptions { ClientId = "synthetic-client" });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.FindResourcesAsync(ws.Id, GoogleResourceKind.Form));
        Assert.Equal(2, proxy.OwnershipReads);
    }

    public class DiscoveryOwnershipProxy : DispatchProxy
    {
        public IWorkspaceService Target { get; set; } = null!;
        public Action AfterFinalRead { get; set; } = null!;
        public int OwnershipReads { get; private set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(Target, args);
            if (targetMethod.Name != nameof(IWorkspaceService.EnsureAuthorizedOwnerAsync)) return result;
            OwnershipReads++;
            return FinishReadAsync((Task)result!);
        }
        private async Task FinishReadAsync(Task read)
        {
            await read;
            if (OwnershipReads == 2) AfterFinalRead();
        }
    }

    [Fact]
    public async Task DiscoveryChecksWorkspaceOwnershipBeforeReadingAnyGoogleMetadata()
    {
        using var h = new Phase2Harness(); await h.RegisterAndSignInAsync("0549900185");
        using var http = new HttpClient(new MockHttpHandler((_, _) => throw new InvalidOperationException("Must not contact Google")));
        var oauth = new DiscoveryOAuth();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => DiscoveryService(h, http, oauth).FindResourcesAsync(Guid.NewGuid(), GoogleResourceKind.Form));
        Assert.Empty(oauth.Requests);
    }

    private static GoogleFormsAndSheetsService DiscoveryService(Phase2Harness h, HttpClient http, IGoogleOAuthService oauth) =>
        new(h.Scope.ContextFactory, h.CurrentUser, h.Workspaces, oauth, h.MemoryCache, http, h.Clock,
            NullLogger<GoogleFormsAndSheetsService>.Instance, directGoogleOptions: new GoogleOAuthOptions { ClientId = "synthetic-desktop-client" });

    private sealed class DiscoveryOAuth : IGoogleOAuthService
    {
        public string Email { get; set; } = "synthetic@example.invalid";
        public bool HasPerFileGrant { get; set; } = true;
        public List<GoogleScopeSelection> Requests { get; } = [];
        public Task<GoogleConnectionStatusDto> GetConnectionStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new GoogleConnectionStatusDto(true, true, Email,
                HasPerFileGrant ? [GoogleOAuthScopes.DriveFile] : [GoogleOAuthScopes.FormsBodyReadOnly, GoogleOAuthScopes.FormsResponsesReadOnly],
                DateTime.UtcNow.AddHours(1), true, "Synthetic connected account"));
        public Task<string> GetValidAccessTokenAsync(GoogleScopeSelection selection, CancellationToken cancellationToken = default)
        { Requests.Add(selection); return Task.FromResult("synthetic-access"); }
        public Task<GoogleSignInResult> SignInAsync(GoogleScopeSelection selection, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Discovery must not request consent");
        public Task DisconnectAndRevokeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<GoogleConnectionTestResult> TestConnectionAsync(string? form = null, string? sheet = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Discovery must not use unrelated endpoints");
    }
}
