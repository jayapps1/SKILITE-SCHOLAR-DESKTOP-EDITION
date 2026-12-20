using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

[Flags]
public enum GoogleScopeSelection
{
    None = 0,
    FormsReadOnly = 1,
    SheetsReadOnly = 2,
    FormsAndSheets = FormsReadOnly | SheetsReadOnly
}

public static class GoogleOAuthScopes
{
    public const string FormsBodyReadOnly = "https://www.googleapis.com/auth/forms.body.readonly";
    public const string FormsResponsesReadOnly = "https://www.googleapis.com/auth/forms.responses.readonly";
    public const string SpreadsheetsReadOnly = "https://www.googleapis.com/auth/spreadsheets.readonly";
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
        return scopes;
    }
}

/// <summary>
/// Configuration for Google OAuth 2.0 Desktop Application client.
/// Never commit ClientSecret or user tokens to source control.
/// </summary>
public sealed class GoogleOAuthOptions
{
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public string AuthorizationEndpoint { get; set; } = "https://accounts.google.com/o/oauth2/v2/auth";
    public string TokenEndpoint { get; set; } = "https://oauth2.googleapis.com/token";
    public string RevocationEndpoint { get; set; } = "https://oauth2.googleapis.com/revoke";
    public string UserInfoEndpoint { get; set; } = "https://openidconnect.googleapis.com/v1/userinfo";
    public int LoopbackPort { get; set; } = 0; // 0 = OS-assigned ephemeral loopback port on 127.0.0.1
    public TimeSpan SignInTimeout { get; set; } = TimeSpan.FromMinutes(3);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);
}

public sealed record GoogleConnectionStatusDto(
    bool IsClientConfigured,
    bool IsConnected,
    string? ConnectedEmail,
    IReadOnlyList<string> GrantedScopes,
    DateTime? AccessTokenExpiresUtc,
    bool HasRefreshToken,
    string? StatusMessage);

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
    string? ErrorMessage);

public sealed record CommitGoogleFormImportRequest(
    Guid WorkspaceId,
    string FormUrlOrId,
    Guid? TargetExistingQuestionnaireId,
    string? OverrideTitle,
    bool ExcludeDetectedPiiFields,
    IReadOnlySet<string>? ExcludedExternalQuestionIds,
    string? ContributorLabel = null,
    bool IsSharedResource = false);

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
