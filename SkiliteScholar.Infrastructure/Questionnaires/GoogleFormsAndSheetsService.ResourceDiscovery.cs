using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class GoogleFormsAndSheetsService : IGoogleResourceDiscoveryService
{
    public async Task<GoogleResourceDiscoveryResult> FindResourcesAsync(Guid workspaceId, GoogleResourceKind kind,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var status = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        // Forms/Sheets read-only scopes cannot enumerate Drive files. Do not silently
        // request broader permissions merely to populate an optional resource selector.
        if (UseJavaBackendProxy || !status.IsConnected
            || !status.GrantedScopes.Contains(GoogleOAuthScopes.DriveFile, StringComparer.Ordinal)
            || string.IsNullOrWhiteSpace(status.ConnectedEmail))
            return new([], "Paste the Form editor link or spreadsheet link. This connection cannot list app-authorized files; existing read access still supports link-based import.", false);

        var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.AppCreatedFiles, cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        var mime = kind == GoogleResourceKind.Form ? "application/vnd.google-apps.form" : "application/vnd.google-apps.spreadsheet";
        var query = Uri.EscapeDataString($"trashed = false and mimeType = '{mime}'");
        var fields = Uri.EscapeDataString("nextPageToken,incompleteSearch,files(id,name,mimeType)");
        var transport = new GoogleCollectionTransport(httpClient);
        var choices = new Dictionary<string, GoogleResourceChoice>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? nextPage = null;
        var complete = true;
        for (var page = 0; page < 5; page++)
        {
            var endpoint = $"https://www.googleapis.com/drive/v3/files?q={query}&fields={fields}&pageSize=100&orderBy=modifiedTime%20desc&spaces=drive";
            if (nextPage is not null) endpoint += "&pageToken=" + Uri.EscapeDataString(nextPage);
            using var response = await transport.SendAsync(HttpMethod.Get, new Uri(endpoint), token,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            CheckCollectionActor(actor);
            var root = response.RootElement;
            if (root.TryGetProperty("incompleteSearch", out var incomplete) && incomplete.ValueKind == System.Text.Json.JsonValueKind.True)
                complete = false;
            if (root.TryGetProperty("files", out var files) && files.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var file in files.EnumerateArray())
                {
                    var id = file.TryGetProperty("id", out var identifier) ? identifier.GetString() : null;
                    var type = file.TryGetProperty("mimeType", out var media) ? media.GetString() : null;
                    var title = file.TryGetProperty("name", out var name) ? name.GetString() : null;
                    if (id is null || !RawGoogleIdRegex().IsMatch(id) || type != mime) continue;
                    // Resource names are display data, never executable links or instructions.
                    var safeTitle = new string((title ?? "Untitled resource").Where(c => !char.IsControl(c)).Take(240).ToArray());
                    choices.TryAdd(id, new(id, safeTitle, kind));
                }
            nextPage = root.TryGetProperty("nextPageToken", out var continuation) ? continuation.GetString() : null;
            if (string.IsNullOrWhiteSpace(nextPage)) { nextPage = null; break; }
            if (nextPage.Length > 4096 || !visited.Add(nextPage)) { complete = false; break; }
        }
        if (nextPage is not null) complete = false;
        var current = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        // Ownership verification itself awaits storage; the session may change during it.
        CheckCollectionActor(actor);
        if (!current.IsConnected || !string.Equals(status.ConnectedEmail, current.ConnectedEmail, StringComparison.OrdinalIgnoreCase)
            || !current.GrantedScopes.Contains(GoogleOAuthScopes.DriveFile, StringComparer.Ordinal))
            throw new UnauthorizedAccessException("The Google account or permissions changed. Find resources again in the intended account.");
        cancellationToken.ThrowIfCancellationRequested();
        return new(choices.Values.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            (complete ? "Files available to this app. " : "Partial list of files available to this app. ")
            + "Other files may not appear under limited permissions; paste their link to import. Selection does not publish or change a file.", complete);
    }
}
