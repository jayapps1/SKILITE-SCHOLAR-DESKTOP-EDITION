using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

[Flags]
public enum GoogleScopeSelection
{
    None = 0,
    FormsReadOnly = 1,
    SheetsReadOnly = 2,
    FormsAndSheets = FormsReadOnly | SheetsReadOnly,
    /// <summary>Explicit opt-in for files created by or individually opened with this desktop client.</summary>
    AppCreatedFiles = 4
}

public static class GoogleOAuthScopes
{
    public const string FormsBodyReadOnly = "https://www.googleapis.com/auth/forms.body.readonly";
    public const string FormsResponsesReadOnly = "https://www.googleapis.com/auth/forms.responses.readonly";
    public const string SpreadsheetsReadOnly = "https://www.googleapis.com/auth/spreadsheets.readonly";
    public const string DriveFile = "https://www.googleapis.com/auth/drive.file";
    public const string OpenId = "openid";
    public const string Email = "email";

    public static IReadOnlyList<string> BuildScopeList(GoogleScopeSelection selection)
    {
        var scopes = new List<string> { OpenId, Email };
        if (selection.HasFlag(GoogleScopeSelection.FormsReadOnly))
        {
            scopes.Add(FormsBodyReadOnly);
            scopes.Add(FormsResponsesReadOnly);
        }
        if (selection.HasFlag(GoogleScopeSelection.SheetsReadOnly))
        {
            scopes.Add(SpreadsheetsReadOnly);
        }
        if (selection.HasFlag(GoogleScopeSelection.AppCreatedFiles)) scopes.Add(DriveFile);
        return scopes;
    }

    /// <summary>
    /// drive.file covers documented Forms/Sheets operations only on files authorised to this app.
    /// The resource endpoint still decides access; this never grants account-wide file access.
    /// </summary>
    public static bool Covers(IEnumerable<string> grantedScopes, string requiredScope)
    {
        var granted = grantedScopes.ToHashSet(StringComparer.Ordinal);
        if (granted.Contains(requiredScope)) return true;
        return granted.Contains(DriveFile) && requiredScope is FormsBodyReadOnly or FormsResponsesReadOnly or SpreadsheetsReadOnly;
    }
}

/// <summary>
/// User-facing connection states for the centrally managed Google Forms &amp; Sheets integration.
/// Distinguishes genuine connectivity failures from missing endpoints, OAuth configuration gaps,
/// authentication/permission issues, and active verification states.
/// </summary>
public enum GoogleIntegrationState
{
    IntegrationUnavailable = 0,
    NotConnected = 1,
    Connecting = 2,
    Connected = 3,
    ConnectionExpired = 4,
    AccessRevoked = 5,
    ConnectionFailed = 6,
    BackendUnavailable = 7,
    AccountLinkingRequired = 8,
    AwaitingGoogleAuthorization = 9,
    InsufficientPermissions = 10,
    IntegrationEndpointUnavailable = 11,
    NetworkError = 12,
    VerificationInProgress = 13
}

/// <summary>
/// Configuration for the centrally managed Google OAuth 2.0 Desktop Application client.
/// Supplied exclusively by the platform administrator or deployment environment via environment variables
/// (<c>SKILITE_GOOGLE_OAUTH_CLIENT_ID</c> and optional <c>SKILITE_GOOGLE_OAUTH_CLIENT_SECRET</c>).
/// Native desktop OAuth clients are treated as public clients; embedded secrets are never a security boundary
/// and sensitive configuration values are never displayed in the desktop UI.
/// </summary>
public sealed class GoogleOAuthOptions
{
    public const string IntegrationUnavailableMessage =
        "Google integration is currently unavailable. Contact the platform administrator or import an Excel or CSV file instead.";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public string AuthorizationEndpoint { get; set; } = "https://accounts.google.com/o/oauth2/v2/auth";
    public string TokenEndpoint { get; set; } = "https://oauth2.googleapis.com/token";
    public string RevocationEndpoint { get; set; } = "https://oauth2.googleapis.com/revoke";
    public string UserInfoEndpoint { get; set; } = "https://openidconnect.googleapis.com/v1/userinfo";
    public int LoopbackPort { get; set; } = 0; // 0 = OS-assigned ephemeral loopback port on 127.0.0.1
    public TimeSpan SignInTimeout { get; set; } = TimeSpan.FromMinutes(3);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);

    public static string GetDisplayLabel(GoogleIntegrationState state) => state switch
    {
        GoogleIntegrationState.IntegrationUnavailable => "OAuth configuration unavailable",
        GoogleIntegrationState.BackendUnavailable => "Backend unavailable",
        GoogleIntegrationState.IntegrationEndpointUnavailable => "Integration endpoint unavailable",
        GoogleIntegrationState.NetworkError => "Network error",
        GoogleIntegrationState.AccountLinkingRequired => "Account linking required",
        GoogleIntegrationState.NotConnected => "Not connected",
        GoogleIntegrationState.Connecting => "Connecting",
        GoogleIntegrationState.AwaitingGoogleAuthorization => "Awaiting Google authorization",
        GoogleIntegrationState.VerificationInProgress => "Verification in progress",
        GoogleIntegrationState.Connected => "Connected",
        GoogleIntegrationState.ConnectionExpired => "Authorization expired",
        GoogleIntegrationState.AccessRevoked => "Authorization revoked",
        GoogleIntegrationState.InsufficientPermissions => "Insufficient permissions",
        GoogleIntegrationState.ConnectionFailed => "Connection failed",
        _ => "Not connected"
    };
}

/// <summary>
/// Centralised deployment configuration for the shared Java integration backend.
/// Production endpoints must use HTTPS; HTTP is permitted only for explicitly configured loopback development hosts.
/// Never treated as an ordinary researcher credential.
/// </summary>
public sealed class JavaIntegrationBackendOptions
{
    public const string DefaultLocalDevelopmentUrl = "http://localhost:8096";

    public string BaseUrl { get; set; } = DefaultLocalDevelopmentUrl;
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(45);
    public TimeSpan OAuthPollTimeout { get; set; } = TimeSpan.FromMinutes(3);
    public TimeSpan OAuthPollInterval { get; set; } = TimeSpan.FromMilliseconds(1500);
    public bool AllowLoopbackHttp { get; set; } = true;

    public bool TryGetValidatedBaseUri(out Uri? uri, out string? error)
    {
        uri = null;
        error = null;
        if (string.IsNullOrWhiteSpace(BaseUrl) || !Uri.TryCreate(BaseUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var parsed))
        {
            error = "Java integration backend URL is invalid.";
            return false;
        }

        if (string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            uri = parsed;
            return true;
        }

        if (AllowLoopbackHttp &&
            string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            (parsed.IsLoopback || string.Equals(parsed.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
        {
            uri = parsed;
            return true;
        }

        error = "Non-loopback Java integration endpoints must use HTTPS.";
        return false;
    }

    /// <summary>
    /// Safely combines a validated backend base URI with a relative API path while preventing
    /// double-slash URLs (e.g. <c>http://localhost:8096//api/v1/...</c>), which Spring Security's
    /// <c>StrictHttpFirewall</c> rejects before reaching the controller.
    /// </summary>
    public static Uri BuildEndpointUri(Uri baseUri, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        var normalizedBase = baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        var normalizedPath = (relativePath ?? string.Empty).TrimStart('/');
        return new Uri($"{normalizedBase}/{normalizedPath}", UriKind.Absolute);
    }

    /// <summary>
    /// Returns only the safe scheme, host, and port for user-facing diagnostics (never credentials or query strings).
    /// </summary>
    public string GetSafeDisplayAddress() =>
        TryGetValidatedBaseUri(out var parsed, out _) && parsed is not null
            ? parsed.GetLeftPart(UriPartial.Authority)
            : "(invalid backend URL)";
}

/// <summary>
/// Sanitized, secret-free diagnostic snapshot for the collapsible Connection Diagnostics panel
/// and Copy Diagnostics action. Never stores tokens, client secrets, passwords, or auth headers.
/// </summary>
public sealed record GoogleConnectionDiagnosticsDto(
    string ConnectionMode,
    string ConfiguredBackendAddress,
    bool IsBackendReachable,
    bool IsIntegrationEndpointAvailable,
    bool IsOAuthConfigured,
    DateTime? LastAttemptUtc,
    int? LastHttpStatusCode,
    string? SanitizedErrorDescription,
    string RecommendedRecoveryAction)
{
    public string BuildRedactedDiagnosticReport(GoogleIntegrationState currentState, DateTime? lastVerifiedUtc = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Skilite Scholar Desktop — Google Integration Diagnostics (Redacted)");
        sb.AppendLine($"Connection Mode: {ConnectionMode}");
        sb.AppendLine($"Configured Backend Address: {SanitizeText(ConfiguredBackendAddress)}");
        sb.AppendLine($"Current State: {GoogleOAuthOptions.GetDisplayLabel(currentState)}");
        sb.AppendLine($"Backend Reachable: {(IsBackendReachable ? "Yes" : "No")}");
        sb.AppendLine($"Integration Endpoint Available: {(IsIntegrationEndpointAvailable ? "Yes" : "No")}");
        sb.AppendLine($"OAuth Configured: {(IsOAuthConfigured ? "Yes" : "No")}");
        sb.AppendLine($"Last Connection Attempt (UTC): {(LastAttemptUtc.HasValue ? LastAttemptUtc.Value.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") : "None")}");
        sb.AppendLine($"Last Verified Check (UTC): {(lastVerifiedUtc.HasValue ? lastVerifiedUtc.Value.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") : "Not verified yet")}");
        if (LastHttpStatusCode.HasValue)
        {
            sb.AppendLine($"Last HTTP Status: HTTP {LastHttpStatusCode.Value}");
        }
        if (!string.IsNullOrWhiteSpace(SanitizedErrorDescription))
        {
            sb.AppendLine($"Error Summary: {SanitizeText(SanitizedErrorDescription)}");
        }
        sb.AppendLine($"Recommended Action: {SanitizeText(RecommendedRecoveryAction)}");
        return sb.ToString().TrimEnd();
    }

    public static string SanitizeText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var clean = System.Text.RegularExpressions.Regex.Replace(
            input,
            @"(?i)(bearer\s+[A-Za-z0-9\-._~+/]+=*|authorization\s*[:=]\s*[^\s,;]+|(?:access_token|refresh_token|client_secret|api_key|password|ticket)\s*[:=]\s*[^\s&;,]+)",
            "[REDACTED]");
        return clean.Length > 500 ? clean[..500] : clean;
    }
}

public sealed record JavaPlatformLinkStatusDto(
    bool IsBackendReachable,
    bool IsGoogleConfiguredOnBackend,
    bool IsLinked,
    string? LinkedEmail,
    DateTime? AccessTokenExpiresUtc,
    string? StatusMessage,
    GoogleIntegrationState? FailureState = null,
    GoogleConnectionDiagnosticsDto? Diagnostics = null);

public sealed record JavaPlatformLinkResult(
    bool Succeeded,
    string? LinkedEmail,
    bool RequiresTotpCode,
    string? ErrorMessage);

/// <summary>
/// Manages explicit, revocable, Windows DPAPI-protected linking between the authenticated local desktop
/// researcher profile and an authorised Skilite Java Platform account. Never links solely by phone or email
/// matching and never replaces local desktop TOTP authentication.
/// </summary>
public interface IJavaPlatformLinkService
{
    Task<JavaPlatformLinkStatusDto> GetLinkStatusAsync(CancellationToken cancellationToken = default);

    Task<JavaPlatformLinkResult> LinkWithCredentialsAsync(
        string email,
        string password,
        string? totpCode = null,
        CancellationToken cancellationToken = default);

    Task<string> GetValidPlatformAccessTokenAsync(CancellationToken cancellationToken = default);

    Task UnlinkAsync(CancellationToken cancellationToken = default);
}

public sealed record GoogleConnectionStatusDto(
    bool IsClientConfigured,
    bool IsConnected,
    string? ConnectedEmail,
    IReadOnlyList<string> GrantedScopes,
    DateTime? AccessTokenExpiresUtc,
    bool HasRefreshToken,
    string? StatusMessage,
    GoogleIntegrationState State = GoogleIntegrationState.NotConnected,
    string? ConnectedDisplayName = null,
    DateTime? LastCheckedUtc = null,
    GoogleConnectionDiagnosticsDto? Diagnostics = null)
{
    public bool IsFormsAuthorized =>
        IsConnected && GoogleOAuthScopes.Covers(GrantedScopes, GoogleOAuthScopes.FormsBodyReadOnly)
        && GoogleOAuthScopes.Covers(GrantedScopes, GoogleOAuthScopes.FormsResponsesReadOnly);

    public bool IsSheetsAuthorized =>
        IsConnected && GoogleOAuthScopes.Covers(GrantedScopes, GoogleOAuthScopes.SpreadsheetsReadOnly);
}

public sealed record GoogleConnectionTestResult(
    bool Succeeded,
    GoogleIntegrationState ResultingState,
    bool AuthenticationVerified,
    bool? ResourceAccessVerified,
    string? ConnectedEmail,
    IReadOnlyList<string> GrantedScopes,
    string SummaryMessage,
    string? DetailMessage,
    DateTime TestedUtc);

public sealed record GoogleSignInResult(
    bool Succeeded,
    string? ConnectedEmail,
    IReadOnlyList<string> GrantedScopes,
    string? ErrorMessage);

public interface IGoogleOAuthService
{
    Task<GoogleConnectionStatusDto> GetConnectionStatusAsync(CancellationToken cancellationToken = default);

    Task<GoogleSignInResult> SignInAsync(
        GoogleScopeSelection requestedScopes,
        CancellationToken cancellationToken = default);

    Task<string> GetValidAccessTokenAsync(
        GoogleScopeSelection requiredScopes,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifies live Google OAuth configuration, token validity/refresh, granted read-only scopes,
    /// live Google API connectivity, and optional non-destructive access to a specific Form or Sheet.
    /// Never reports success based solely on local configuration checks.
    /// </summary>
    Task<GoogleConnectionTestResult> TestConnectionAsync(
        string? optionalFormUrlOrId = null,
        string? optionalSpreadsheetUrlOrId = null,
        CancellationToken cancellationToken = default);

    Task DisconnectAndRevokeAsync(CancellationToken cancellationToken = default);
}

// ==================== GOOGLE FORMS IMPORT & PREVIEW ====================

public sealed record GoogleFormQuestionPreviewDto(
    string ExternalQuestionId,
    string? SectionTitle,
    string? ExternalGroupTitle,
    string QuestionText,
    QuestionnaireQuestionType MappedQuestionType,
    bool IsRequired,
    IReadOnlyList<string> OptionLabels,
    int? ScaleMin,
    int? ScaleMax,
    string? ScaleMinLabel,
    string? ScaleMaxLabel,
    bool IsUnsupportedType,
    string? UnsupportedTypeNote,
    bool IsPotentialPiiField,
    bool IncludeByDefault);

public sealed record GoogleFormImportPreviewResult(
    bool Succeeded,
    string? FormId,
    string? SourceUrl,
    string? Title,
    string? Description,
    int QuestionCount,
    int ResponseCount,
    int UnsupportedQuestionCount,
    int DetectedPiiFieldCount,
    IReadOnlyList<GoogleFormQuestionPreviewDto> Questions,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage,
    string? RevisionId = null,
    string? LinkedSheetId = null,
    IReadOnlyList<string>? Sections = null,
    IReadOnlyList<string>? GuidanceItems = null,
    string? StructureRetrievalWarning = null);

public sealed record CommitGoogleFormImportRequest(
    Guid WorkspaceId,
    string FormUrlOrId,
    Guid? TargetExistingQuestionnaireId,
    string? OverrideTitle,
    bool ExcludeDetectedPiiFields,
    IReadOnlySet<string>? ExcludedExternalQuestionIds,
    string? ContributorLabel = null,
    bool IsSharedResource = false,
    bool IncludeResponses = true);

// ==================== GOOGLE SHEETS IMPORT & PREVIEW ====================

public sealed record GoogleSheetTabDto(
    string SheetId,
    string Title,
    int RowCount,
    int ColumnCount);

public sealed record GoogleSheetImportPreviewResult(
    bool Succeeded,
    string? SpreadsheetId,
    string? SpreadsheetTitle,
    string? SourceUrl,
    IReadOnlyList<GoogleSheetTabDto> AvailableWorksheets,
    string? SelectedWorksheetTitle,
    string? SelectedWorksheetId,
    string? SelectedRange,
    TabularImportPreviewResult? TabularPreview,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage);

public sealed record CommitGoogleSheetImportRequest(
    Guid WorkspaceId,
    string SpreadsheetUrlOrId,
    string WorksheetTitle,
    string? WorksheetId,
    string? Range,
    int HeaderRowIndex,
    Guid? TargetExistingQuestionnaireId,
    string? NewQuestionnaireTitle,
    string? RowIdentityColumnHeader,
    IReadOnlyList<TabularColumnMappingDto> ColumnMappings,
    string? ContributorLabel = null,
    bool IsSharedResource = false);

// ==================== SYNCHRONISATION & RECONCILIATION ====================

public sealed record ResponseSyncOutcome(
    bool Succeeded,
    Guid QuestionnaireId,
    int NewDatasetRevision,
    int NewResponsesAdded,
    int ExistingResponsesUpdated,
    int ProtectedCleanedOverrides,
    int RemoteDeletedFlaggedForReview,
    int TotalResponsesAfterSync,
    bool RequiresReconciliationPreview,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage,
    DateTime SyncedUtc);

public interface IGoogleFormsAndSheetsService
{
    Task<GoogleFormImportPreviewResult> InspectGoogleFormAsync(
        string formUrlOrId,
        CancellationToken cancellationToken = default);

    Task<TabularImportOutcome> CommitGoogleFormImportAsync(
        CommitGoogleFormImportRequest request,
        CancellationToken cancellationToken = default);

    Task<GoogleSheetImportPreviewResult> InspectGoogleSheetAsync(
        string spreadsheetUrlOrId,
        string? worksheetTitle = null,
        string? range = null,
        int? headerRowIndex = null,
        IReadOnlyList<QuestionnaireQuestionDto>? existingQuestions = null,
        CancellationToken cancellationToken = default);

    Task<TabularImportOutcome> CommitGoogleSheetImportAsync(
        CommitGoogleSheetImportRequest request,
        CancellationToken cancellationToken = default);

    Task<ResponseSyncOutcome> RefreshConnectedResponsesAsync(
        Guid workspaceId,
        Guid questionnaireId,
        bool forceFullReconciliation = false,
        CancellationToken cancellationToken = default);
}

// ==================== SEPARATE QUESTIONNAIRE DOCUMENT EXTRACTION & TEAM MERGE ====================

public sealed record ExtractedQuestionCandidateDto(
    string SectionTitle,
    string QuestionText,
    QuestionnaireQuestionType SuggestedType,
    bool IsRequired,
    IReadOnlyList<string> DetectedOptions);

public sealed record QuestionnaireDocumentExtractionResult(
    bool Succeeded,
    string? SuggestedTitle,
    string? SourceFileName,
    IReadOnlyList<ExtractedQuestionCandidateDto> Questions,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage);

public interface IQuestionnaireDocumentExtractorService
{
    Task<QuestionnaireDocumentExtractionResult> ExtractFromFileAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    QuestionnaireDocumentExtractionResult ExtractFromText(
        string rawText,
        string? suggestedTitle = null);

    IReadOnlyList<TabularColumnSuggestionDto> SuggestColumnMappings(
        IReadOnlyList<TabularColumnSuggestionDto> columns,
        IReadOnlyList<QuestionnaireQuestionDto> existingQuestions);
}
