using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>
/// Authorised Google Forms API v1 and Google Sheets API v4 integration + idempotent response synchronisation.
/// Reuses existing Questionnaire entities, workspace/researcher ownership checks, and dataset revisions.
/// Never bypasses Google permissions, never executes remote scripts/macros/formulas, never logs tokens or PII,
/// and never silently overwrites researcher-cleaned values or deletes local responses.
/// </summary>
public sealed partial class GoogleFormsAndSheetsService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IGoogleOAuthService googleOAuth,
    IMemoryCacheService memoryCache,
    HttpClient httpClient,
    TimeProvider timeProvider,
    ILogger<GoogleFormsAndSheetsService> logger,
    JavaIntegrationBackendOptions? javaBackendOptions = null,
    GoogleOAuthOptions? directGoogleOptions = null) : IGoogleFormsAndSheetsService, IGoogleQuestionnaireCollectionService
{
    private const string FormsApiBase = "https://forms.googleapis.com/v1/forms";
    private const string SheetsApiBase = "https://sheets.googleapis.com/v4/spreadsheets";

    private bool UseJavaBackendProxy =>
        (directGoogleOptions is null || !directGoogleOptions.IsConfigured) &&
        javaBackendOptions is not null &&
        javaBackendOptions.TryGetValidatedBaseUri(out _, out _);

    [GeneratedRegex(@"/forms/d/e/[^/\s]+", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PublicResponderFormUrlRegex();

    [GeneratedRegex(@"/forms/d/(?<id>[A-Za-z0-9_\-]{10,120})", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EditorFormUrlRegex();

    [GeneratedRegex(@"/spreadsheets/d/(?<id>[A-Za-z0-9_\-]{10,120})", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SpreadsheetUrlRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{10,120}$", RegexOptions.Compiled)]
    private static partial Regex RawGoogleIdRegex();

    private static readonly string[] PiiKeywords =
    [
        "email", "e-mail", "full name", "your name", "first name", "last name", "surname",
        "phone number", "telephone", "mobile number", "whatsapp number", "student id", "index number",
        "matric", "home address", "national id", "ghana card"
    ];

    public static bool TryParseGoogleFormId(string? input, out string formId, out string? error)
    {
        formId = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Enter a Google Forms editor link or valid Form ID.";
            return false;
        }

        var trimmed = input.Trim();
        if (PublicResponderFormUrlRegex().IsMatch(trimmed))
        {
            error = "Public response-submission links (/forms/d/e/...) do not authorize API access to private submitted responses. Paste the Google Forms editor link (/forms/d/<FORM_ID>/edit) or Form ID that your Google account has permission to access.";
            return false;
        }

        var urlMatch = EditorFormUrlRegex().Match(trimmed);
        if (urlMatch.Success)
        {
            formId = urlMatch.Groups["id"].Value;
            return true;
        }

        if (RawGoogleIdRegex().IsMatch(trimmed))
        {
            formId = trimmed;
            return true;
        }

        error = "Unrecognized Google Forms link or Form ID. Paste an authorized /forms/d/<FORM_ID>/edit link or valid Form ID.";
        return false;
    }

    public static bool TryParseGoogleSpreadsheetId(string? input, out string spreadsheetId, out string? error)
    {
        spreadsheetId = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Enter an authorized Google Sheets link or valid Spreadsheet ID.";
            return false;
        }

        var trimmed = input.Trim();
        var urlMatch = SpreadsheetUrlRegex().Match(trimmed);
        if (urlMatch.Success)
        {
            spreadsheetId = urlMatch.Groups["id"].Value;
            return true;
        }

        if (RawGoogleIdRegex().IsMatch(trimmed))
        {
            spreadsheetId = trimmed;
            return true;
        }

        error = "Unrecognized Google Sheets link or Spreadsheet ID.";
        return false;
    }

    public async Task<GoogleFormImportPreviewResult> InspectGoogleFormAsync(
        string formUrlOrId,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseGoogleFormId(formUrlOrId, out var formId, out var idError))
        {
            return FailFormPreview(idError!);
        }

        try
        {
            var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly, cancellationToken).ConfigureAwait(false);
            var payload = await FetchFormPayloadAsync(formId, token, cancellationToken).ConfigureAwait(false);

            // Alternative recovery: if responses were retrieved but structure was unexpectedly empty without
            // an explicit permission error, retry the form structure request once automatically.
            if (payload.Questions.Count == 0 && payload.Responses.Count > 0 && string.IsNullOrWhiteSpace(payload.FormStructureError))
            {
                logger.LogWarning("Google Form {FormId} returned {ResponseCount} responses with 0 questions; retrying form structure fetch once.", formId, payload.Responses.Count);
                payload = await FetchFormPayloadAsync(formId, token, cancellationToken).ConfigureAwait(false);
            }

            var title = payload.Title;
            var description = payload.Description;
            var questions = payload.Questions;
            var warnings = payload.Warnings;
            var responses = payload.Responses;

            var unsupportedCount = questions.Count(q => q.IsUnsupportedType);
            var piiCount = questions.Count(q => q.IsPotentialPiiField);

            if (unsupportedCount > 0)
            {
                warnings.Add($"{unsupportedCount} question(s) use a Google Forms type not directly modeled; their source metadata is preserved as reviewable items.");
            }
            if (piiCount > 0)
            {
                warnings.Add($"Detected {piiCount} potential personal-information field(s) (e.g. email/name/phone). They are excluded by default for research privacy.");
            }

            string? structureWarning = null;
            if (questions.Count == 0)
            {
                structureWarning = !string.IsNullOrWhiteSpace(payload.FormStructureError)
                    ? $"{responses.Count} response(s) were retrieved, but the questionnaire structure could not be loaded: {payload.FormStructureError}"
                    : responses.Count > 0
                        ? $"{responses.Count} response(s) were retrieved, but no questionnaire questions were returned. Retry retrieving the questions, verify your Google Forms permissions, or import from a linked Google Sheet instead."
                        : "No readable questions were found in this Google Form. Add questions in Google Forms or import from a response spreadsheet instead.";
                warnings.Add(structureWarning);
            }

            return new GoogleFormImportPreviewResult(
                Succeeded: true,
                FormId: formId,
                SourceUrl: $"https://docs.google.com/forms/d/{formId}/edit",
                Title: title,
                Description: description,
                QuestionCount: questions.Count,
                ResponseCount: responses.Count,
                UnsupportedQuestionCount: unsupportedCount,
                DetectedPiiFieldCount: piiCount,
                Questions: questions,
                Warnings: warnings,
                ErrorMessage: null,
                RevisionId: payload.RevisionId,
                LinkedSheetId: payload.LinkedSheetId,
                Sections: payload.Sections,
                GuidanceItems: payload.GuidanceItems,
                StructureRetrievalWarning: structureWarning);
        }
        catch (OperationCanceledException)
        {
            return FailFormPreview("Google Forms inspection was cancelled.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to inspect Google Form {FormId}", formId);
            return FailFormPreview(FormatFriendlyGoogleError(ex, "Google Forms"));
        }
    }

    public async Task<TabularImportOutcome> CommitGoogleFormImportAsync(
        CommitGoogleFormImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryParseGoogleFormId(request.FormUrlOrId, out var formId, out var idError))
        {
            return new TabularImportOutcome(false, null, 0, 0, 0, [], idError);
        }

        var (researcherId, _) = await EnsureAuthorizedWorkspaceAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);

        try
        {
            var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly, cancellationToken).ConfigureAwait(false);
            var connStatus = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
            var payload = await FetchFormPayloadAsync(formId, token, cancellationToken).ConfigureAwait(false);
            var title = payload.Title;
            var description = payload.Description;
            var parsedQuestions = payload.Questions;
            var warnings = payload.Warnings;
            var remoteResponses = request.IncludeResponses ? payload.Responses : [];

            if (parsedQuestions.Count == 0)
            {
                var msg = payload.Responses.Count > 0
                    ? $"{payload.Responses.Count} response(s) were retrieved, but the questionnaire structure could not be loaded. Retry retrieving the questions, review your Google Forms permissions, or import from the linked Google Sheet instead."
                    : "No questionnaire questions were retrieved from Google Forms. Empty questionnaires cannot be imported.";
                return new TabularImportOutcome(false, null, 0, 0, 0, warnings, msg);
            }

            var afterPii = parsedQuestions
                .Where(q => !(request.ExcludeDetectedPiiFields && q.IsPotentialPiiField))
                .ToList();
            if (afterPii.Count == 0)
            {
                return new TabularImportOutcome(false, null, 0, 0, 0, warnings,
                    "All detected questions were excluded by the personal-information filter. Uncheck PII exclusion or select eligible questions to import.");
            }

            var selectedQuestions = afterPii
                .Where(q => request.ExcludedExternalQuestionIds is null || !request.ExcludedExternalQuestionIds.Contains(q.ExternalQuestionId))
                .ToList();

            if (selectedQuestions.Count == 0)
            {
                return new TabularImportOutcome(false, null, 0, 0, 0, warnings,
                    "No questions are currently selected. Select at least one question before importing.");
            }

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            ResearchQuestionnaire questionnaire;
            if (request.TargetExistingQuestionnaireId.HasValue)
            {
                questionnaire = await LoadQuestionnaireGraphAsync(db, request.WorkspaceId, researcherId, request.TargetExistingQuestionnaireId.Value, cancellationToken).ConfigureAwait(false)
                    ?? throw new UnauthorizedAccessException("Target questionnaire not found or unauthorized.");
            }
            else
            {
                // Duplicate prevention: reuse an existing active Google Forms questionnaire in this workspace with the same stable Form ID.
                var existingSameForm = await db.ResearchQuestionnaires
                    .Where(q => q.WorkspaceId == request.WorkspaceId && q.ResearcherId == researcherId &&
                                q.SourceType == DatasetSourceType.GoogleForms && q.ExternalResourceId == formId)
                    .Select(q => q.Id)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (existingSameForm != Guid.Empty)
                {
                    questionnaire = await LoadQuestionnaireGraphAsync(db, request.WorkspaceId, researcherId, existingSameForm, cancellationToken).ConfigureAwait(false)
                        ?? throw new UnauthorizedAccessException("Existing questionnaire not found or unauthorized.");
                }
                else
                {
                    var finalTitle = string.IsNullOrWhiteSpace(request.OverrideTitle) ? title : request.OverrideTitle.Trim();
                    questionnaire = new ResearchQuestionnaire
                    {
                        Id = Guid.NewGuid(),
                        WorkspaceId = request.WorkspaceId,
                        ResearcherId = researcherId,
                        Title = Truncate(finalTitle, ResearchQuestionnaire.MaxTitleLength)!,
                        Description = Truncate(description, ResearchQuestionnaire.MaxDescriptionLength),
                        Status = QuestionnaireStatus.Active,
                        SourceType = DatasetSourceType.GoogleForms,
                        DatasetRevision = 0,
                        ExternalResourceId = formId,
                        ExternalResourceUrl = $"https://docs.google.com/forms/d/{formId}/edit",
                        ConnectedGoogleAccountEmail = connStatus.ConnectedEmail,
                        IsSharedExternalResource = request.IsSharedResource,
                        CreatedUtc = utcNow,
                        UpdatedUtc = utcNow
                    };
                    db.ResearchQuestionnaires.Add(questionnaire);
                }
            }

            // Upsert questions by stable ExternalQuestionId (preserving existing mappings and stable GUIDs!).
            var existingByExtId = questionnaire.Questions
                .Where(q => !string.IsNullOrWhiteSpace(q.ExternalQuestionId))
                .ToDictionary(q => q.ExternalQuestionId!, StringComparer.Ordinal);
            var questionMap = new Dictionary<string, QuestionnaireQuestion>(StringComparer.Ordinal);
            var nextOrder = questionnaire.Questions.Count;
            var createdQuestions = 0;

            foreach (var pq in selectedQuestions)
            {
                if (existingByExtId.TryGetValue(pq.ExternalQuestionId, out var existingQ))
                {
                    questionMap[pq.ExternalQuestionId] = existingQ;
                    continue;
                }

                var newQ = new QuestionnaireQuestion
                {
                    Id = Guid.NewGuid(),
                    QuestionnaireId = questionnaire.Id,
                    SectionTitle = Truncate(pq.SectionTitle, QuestionnaireQuestion.MaxSectionTitleLength),
                    VariableCode = $"Q{nextOrder + 1}",
                    QuestionText = Truncate(pq.QuestionText, QuestionnaireQuestion.MaxQuestionTextLength)!,
                    QuestionType = pq.MappedQuestionType,
                    IsRequired = pq.IsRequired,
                    DisplayOrder = nextOrder++,
                    ScaleMin = pq.ScaleMin,
                    ScaleMax = pq.ScaleMax,
                    ScaleMinLabel = Truncate(pq.ScaleMinLabel, 120),
                    ScaleMaxLabel = Truncate(pq.ScaleMaxLabel, 120),
                    ExternalQuestionId = pq.ExternalQuestionId,
                    ExternalGroupTitle = Truncate(pq.ExternalGroupTitle, 300),
                    IsUnsupportedExternalType = pq.IsUnsupportedType,
                    UnsupportedTypeNote = Truncate(pq.UnsupportedTypeNote, 400),
                    IsPotentialPiiField = pq.IsPotentialPiiField,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };

                for (var oi = 0; oi < pq.OptionLabels.Count; oi++)
                {
                    var opt = new QuestionnaireQuestionOption
                    {
                        Id = Guid.NewGuid(),
                        QuestionId = newQ.Id,
                        Label = Truncate(pq.OptionLabels[oi], QuestionnaireQuestionOption.MaxLabelLength)!,
                        NumericValue = pq.MappedQuestionType == QuestionnaireQuestionType.LikertScale ? oi + 1 : null,
                        DisplayOrder = oi
                    };
                    newQ.Options.Add(opt);
                    db.QuestionnaireQuestionOptions.Add(opt);
                }

                questionnaire.Questions.Add(newQ);
                db.QuestionnaireQuestions.Add(newQ);
                questionMap[pq.ExternalQuestionId] = newQ;
                createdQuestions++;
            }

            // Upsert responses idempotently by ExternalResponseId.
            var (added, _, _, warningCount) = UpsertRemoteResponses(
                db, questionnaire, questionMap, remoteResponses, request.ContributorLabel, utcNow);

            QuestionnaireWorkbenchService.FlagPotentialDuplicateRespondents(questionnaire);

            questionnaire.DatasetRevision++;
            questionnaire.LastSyncedUtc = utcNow;
            questionnaire.LastSyncStatus = "Synced";
            questionnaire.LastSyncError = null;
            questionnaire.ConnectedGoogleAccountEmail = connStatus.ConnectedEmail ?? questionnaire.ConnectedGoogleAccountEmail;
            questionnaire.UpdatedUtc = utcNow;

            var rev = new QuestionnaireDatasetRevision
            {
                Id = Guid.NewGuid(),
                QuestionnaireId = questionnaire.Id,
                RevisionNumber = questionnaire.DatasetRevision,
                SourceType = DatasetSourceType.GoogleForms,
                ExternalResourceId = formId,
                ContributorLabel = Truncate(request.ContributorLabel, 160),
                ImportedRowCount = added,
                Summary = $"Imported {added} Google Forms response(s) and {createdQuestions} question(s)" +
                          (string.IsNullOrWhiteSpace(request.ContributorLabel) ? "." : $" (Contributor: {request.ContributorLabel})."),
                CreatedUtc = utcNow
            };
            questionnaire.Revisions.Add(rev);
            db.QuestionnaireDatasetRevisions.Add(rev);

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            memoryCache.InvalidateWorkspace(request.WorkspaceId);
            return new TabularImportOutcome(true, questionnaire.Id, createdQuestions, added, warningCount, warnings, null);
        }
        catch (OperationCanceledException)
        {
            return new TabularImportOutcome(false, null, 0, 0, 0, [], "Google Forms import was cancelled.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Google Forms commit failed for {FormId}", formId);
            return new TabularImportOutcome(false, null, 0, 0, 0, [], FormatFriendlyGoogleError(ex, "Google Forms"));
        }
    }

    public async Task<GoogleSheetImportPreviewResult> InspectGoogleSheetAsync(
        string spreadsheetUrlOrId,
        string? worksheetTitle = null,
        string? range = null,
        int? headerRowIndex = null,
        IReadOnlyList<QuestionnaireQuestionDto>? existingQuestions = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseGoogleSpreadsheetId(spreadsheetUrlOrId, out var spreadsheetId, out var idError))
        {
            return FailSheetPreview(idError!);
        }

        try
        {
            var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.SheetsReadOnly, cancellationToken).ConfigureAwait(false);
            var effectiveRange = string.IsNullOrWhiteSpace(range) ? "A1:ZZ5000" : range.Trim();
            var (spreadsheetTitle, tabs, selectedTab, rows) = await FetchSpreadsheetPayloadAsync(
                spreadsheetId, worksheetTitle, effectiveRange, token, cancellationToken).ConfigureAwait(false);
            if (tabs.Count == 0 || selectedTab is null)
            {
                return FailSheetPreview("The Google Spreadsheet contains no readable worksheet tabs.");
            }

            var tabularPreview = BuildTabularPreviewFromRows(
                rows, spreadsheetTitle, selectedTab.Title, headerRowIndex, existingQuestions);

            var warnings = new List<string>(tabularPreview.Warnings);
            if (!tabularPreview.Succeeded)
            {
                return FailSheetPreview(tabularPreview.ErrorMessage ?? "Selected worksheet range contains no rows.");
            }

            return new GoogleSheetImportPreviewResult(
                Succeeded: true,
                SpreadsheetId: spreadsheetId,
                SpreadsheetTitle: spreadsheetTitle,
                SourceUrl: $"https://docs.google.com/spreadsheets/d/{spreadsheetId}/edit",
                AvailableWorksheets: tabs,
                SelectedWorksheetTitle: selectedTab.Title,
                SelectedWorksheetId: selectedTab.SheetId,
                SelectedRange: effectiveRange,
                TabularPreview: tabularPreview,
                Warnings: warnings,
                ErrorMessage: null);
        }
        catch (OperationCanceledException)
        {
            return FailSheetPreview("Google Sheets inspection was cancelled.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to inspect Google Sheet {SpreadsheetId}", spreadsheetId);
            return FailSheetPreview(FormatFriendlyGoogleError(ex, "Google Sheets"));
        }
    }

    public async Task<TabularImportOutcome> CommitGoogleSheetImportAsync(
        CommitGoogleSheetImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryParseGoogleSpreadsheetId(request.SpreadsheetUrlOrId, out var spreadsheetId, out var idError))
        {
            return new TabularImportOutcome(false, null, 0, 0, 0, [], idError);
        }

        var (researcherId, _) = await EnsureAuthorizedWorkspaceAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);

        try
        {
            var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.SheetsReadOnly, cancellationToken).ConfigureAwait(false);
            var connStatus = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
            var effectiveRange = string.IsNullOrWhiteSpace(request.Range) ? "A1:ZZ5000" : request.Range.Trim();
            var (spreadsheetTitle, tabs, tab, allRows) = await FetchSpreadsheetPayloadAsync(
                spreadsheetId, request.WorksheetTitle, effectiveRange, token, cancellationToken).ConfigureAwait(false);
            if (tabs.Count == 0 || tab is null)
            {
                return new TabularImportOutcome(false, null, 0, 0, 0, [], "The Google Spreadsheet contains no readable worksheet tabs.");
            }

            if (allRows.Count <= request.HeaderRowIndex)
            {
                return new TabularImportOutcome(false, null, 0, 0, 0, [], "Header row index exceeds the number of rows in the selected Google Sheet.");
            }

            var includedMappings = request.ColumnMappings.Where(m => m.IncludeColumn).ToList();
            if (includedMappings.Count == 0)
            {
                return new TabularImportOutcome(false, null, 0, 0, 0, [], "Select at least one column to import.");
            }

            var headerRow = allRows[request.HeaderRowIndex];
            var rowIdColIdx = FindRowIdentityColumnIndex(headerRow, request.RowIdentityColumnHeader);

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            ResearchQuestionnaire questionnaire;
            if (request.TargetExistingQuestionnaireId.HasValue)
            {
                questionnaire = await LoadQuestionnaireGraphAsync(db, request.WorkspaceId, researcherId, request.TargetExistingQuestionnaireId.Value, cancellationToken).ConfigureAwait(false)
                    ?? throw new UnauthorizedAccessException("Target questionnaire not found or unauthorized.");
            }
            else
            {
                var finalTitle = string.IsNullOrWhiteSpace(request.NewQuestionnaireTitle) ? spreadsheetTitle : request.NewQuestionnaireTitle.Trim();
                questionnaire = new ResearchQuestionnaire
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = request.WorkspaceId,
                    ResearcherId = researcherId,
                    Title = Truncate(finalTitle, ResearchQuestionnaire.MaxTitleLength)!,
                    Description = $"Imported from Google Sheets ({spreadsheetTitle} · {tab.Title})",
                    Status = QuestionnaireStatus.Active,
                    SourceType = DatasetSourceType.GoogleSheets,
                    DatasetRevision = 0,
                    ExternalResourceId = spreadsheetId,
                    ExternalResourceUrl = $"https://docs.google.com/spreadsheets/d/{spreadsheetId}/edit",
                    ExternalWorksheetId = request.WorksheetId ?? tab.SheetId,
                    SourceWorksheetName = tab.Title,
                    ExternalRange = effectiveRange,
                    ExternalRowIdentityColumn = Truncate(request.RowIdentityColumnHeader, 200),
                    ConnectedGoogleAccountEmail = connStatus.ConnectedEmail,
                    IsSharedExternalResource = request.IsSharedResource,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                db.ResearchQuestionnaires.Add(questionnaire);
            }

            var existingById = questionnaire.Questions.ToDictionary(q => q.Id);
            var questionByColIdx = new Dictionary<int, QuestionnaireQuestion>();
            var timestampColIdx = includedMappings.FirstOrDefault(m => m.TreatAsTimestampMetadata)?.ColumnIndex;
            var nextOrder = questionnaire.Questions.Count;
            var questionsCreated = 0;

            foreach (var col in includedMappings.Where(m => !m.TreatAsTimestampMetadata))
            {
                if (col.TargetExistingQuestionId.HasValue && existingById.TryGetValue(col.TargetExistingQuestionId.Value, out var existingQ))
                {
                    questionByColIdx[col.ColumnIndex] = existingQ;
                    continue;
                }

                var rawHeader = col.ColumnIndex < headerRow.Count ? headerRow[col.ColumnIndex]?.Trim() : $"Column {col.ColumnIndex + 1}";
                var qText = string.IsNullOrWhiteSpace(col.QuestionText) ? rawHeader! : col.QuestionText.Trim();
                var newQ = new QuestionnaireQuestion
                {
                    Id = Guid.NewGuid(),
                    QuestionnaireId = questionnaire.Id,
                    SectionTitle = Truncate(string.IsNullOrWhiteSpace(col.SectionTitle) ? tab.Title : col.SectionTitle, QuestionnaireQuestion.MaxSectionTitleLength),
                    VariableCode = $"Q{nextOrder + 1}",
                    QuestionText = Truncate(qText, QuestionnaireQuestion.MaxQuestionTextLength)!,
                    QuestionType = col.QuestionType,
                    IsRequired = col.IsRequired,
                    DisplayOrder = nextOrder++,
                    OriginalColumnHeader = Truncate(rawHeader, 300),
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };

                var opts = (col.OptionLabels ?? []).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                for (var oi = 0; oi < opts.Count; oi++)
                {
                    var opt = new QuestionnaireQuestionOption
                    {
                        Id = Guid.NewGuid(),
                        QuestionId = newQ.Id,
                        Label = Truncate(opts[oi], QuestionnaireQuestionOption.MaxLabelLength)!,
                        DisplayOrder = oi
                    };
                    newQ.Options.Add(opt);
                    db.QuestionnaireQuestionOptions.Add(opt);
                }

                questionnaire.Questions.Add(newQ);
                db.QuestionnaireQuestions.Add(newQ);
                questionByColIdx[col.ColumnIndex] = newQ;
                questionsCreated++;
            }

            var remoteRows = BuildRemoteResponsesFromSheetRows(allRows, request.HeaderRowIndex, rowIdColIdx, timestampColIdx, questionByColIdx, utcNow);
            var qByKey = questionByColIdx.Values.ToDictionary(q => q.Id.ToString("N"), StringComparer.Ordinal);
            var (added, updated, _, warningCount) = UpsertRemoteResponses(db, questionnaire, qByKey, remoteRows, request.ContributorLabel, utcNow);

            QuestionnaireWorkbenchService.FlagPotentialDuplicateRespondents(questionnaire);

            questionnaire.DatasetRevision++;
            questionnaire.LastSyncedUtc = utcNow;
            questionnaire.LastSyncStatus = "Synced";
            questionnaire.LastSyncError = null;
            questionnaire.UpdatedUtc = utcNow;

            var rev = new QuestionnaireDatasetRevision
            {
                Id = Guid.NewGuid(),
                QuestionnaireId = questionnaire.Id,
                RevisionNumber = questionnaire.DatasetRevision,
                SourceType = DatasetSourceType.GoogleSheets,
                ExternalResourceId = spreadsheetId,
                WorksheetName = tab.Title,
                ContributorLabel = Truncate(request.ContributorLabel, 160),
                ImportedRowCount = added + updated,
                Summary = $"Imported {added} new and {updated} updated row(s) from Google Sheets '{spreadsheetTitle}' ({tab.Title}).",
                CreatedUtc = utcNow
            };
            questionnaire.Revisions.Add(rev);
            db.QuestionnaireDatasetRevisions.Add(rev);

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            memoryCache.InvalidateWorkspace(request.WorkspaceId);
            return new TabularImportOutcome(true, questionnaire.Id, questionsCreated, added + updated, warningCount, [], null);
        }
        catch (OperationCanceledException)
        {
            return new TabularImportOutcome(false, null, 0, 0, 0, [], "Google Sheets import was cancelled.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Google Sheets commit failed for {SpreadsheetId}", spreadsheetId);
            return new TabularImportOutcome(false, null, 0, 0, 0, [], FormatFriendlyGoogleError(ex, "Google Sheets"));
        }
    }

    public async Task<ResponseSyncOutcome> RefreshConnectedResponsesAsync(
        Guid workspaceId,
        Guid questionnaireId,
        bool forceFullReconciliation = false,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var questionnaire = await LoadQuestionnaireGraphAsync(db, workspaceId, researcherId, questionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        var publishedCollection = await db.GoogleQuestionnairePublications.AsNoTracking().Where(p => p.WorkspaceId == workspaceId
            && p.ResearcherId == researcherId && p.QuestionnaireId == questionnaireId && p.IsCurrent && p.PublicationState == GooglePublicationState.Published)
            .OrderByDescending(p => p.PublishedUtc).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (publishedCollection is not null)
        {
            var unavailableBefore = questionnaire.Respondents.Count(r => r.ExternalSourceResourceId == publishedCollection.ExternalFormId && r.IsRemoteDeletedPendingReview);
            var result = await SynchronizeAsync(new(workspaceId, publishedCollection.Id, Guid.NewGuid(), forceFullReconciliation), cancellationToken).ConfigureAwait(false);
            await using var current = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var revision = await current.ResearchQuestionnaires.Where(q => q.Id == questionnaireId && q.ResearcherId == researcherId && q.WorkspaceId == workspaceId)
                .Select(q => new { q.DatasetRevision, Count = q.Respondents.Count }).SingleAsync(cancellationToken).ConfigureAwait(false);
            var conflict = await current.GoogleQuestionnairePublications.AnyAsync(p => p.Id == publishedCollection.Id && p.ResearcherId == researcherId
                && p.SynchronizationState == GoogleSynchronizationState.Conflict, cancellationToken).ConfigureAwait(false);
            CheckCollectionActor(researcherId);
            return new(result.Succeeded, questionnaireId, revision.DatasetRevision, result.Added, result.Updated, result.PreservedOverrides,
                Math.Max(0, result.Reconciliation.UnavailableRemotely - unavailableBefore), revision.Count, conflict, result.Reconciliation.Explanations,
                result.Succeeded ? null : result.Message, timeProvider.GetUtcNow().UtcDateTime);
        }

        if (string.IsNullOrWhiteSpace(questionnaire.ExternalResourceId) ||
            questionnaire.SourceType is not (DatasetSourceType.GoogleForms or DatasetSourceType.GoogleSheets))
        {
            return new ResponseSyncOutcome(false, questionnaireId, questionnaire.DatasetRevision, 0, 0, 0, 0,
                questionnaire.Respondents.Count, false, [], "This questionnaire is not linked to an external Google Form or Google Sheet.", utcNow);
        }

        try
        {
            if (questionnaire.SourceType == DatasetSourceType.GoogleForms)
            {
                return await RefreshGoogleFormInternalAsync(db, questionnaire, utcNow, cancellationToken).ConfigureAwait(false);
            }

            return await RefreshGoogleSheetInternalAsync(db, questionnaire, utcNow, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new ResponseSyncOutcome(false, questionnaireId, questionnaire.DatasetRevision, 0, 0, 0, 0,
                questionnaire.Respondents.Count, false, [], "Synchronisation was cancelled.", utcNow);
        }
        catch (Exception ex)
        {
            var friendly = FormatFriendlyGoogleError(ex, questionnaire.SourceType == DatasetSourceType.GoogleForms ? "Google Forms" : "Google Sheets");
            // A rolled-back transaction may still have pending tracked entities. Never save
            // that failed batch while attempting to record its diagnostic status.
            db.ChangeTracker.Clear();
            CheckCollectionActor(researcherId);
            var failed = await db.ResearchQuestionnaires.SingleAsync(q => q.Id == questionnaireId && q.ResearcherId == researcherId
                && q.WorkspaceId == workspaceId, CancellationToken.None).ConfigureAwait(false);
            failed.LastSyncStatus = "Error";
            failed.LastSyncError = Truncate(friendly, 600);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);

            return new ResponseSyncOutcome(false, questionnaireId, questionnaire.DatasetRevision, 0, 0, 0, 0,
                questionnaire.Respondents.Count, false, [], friendly, utcNow);
        }
    }

    private async Task<ResponseSyncOutcome> RefreshGoogleFormInternalAsync(
        ScholarDbContext db,
        ResearchQuestionnaire questionnaire,
        DateTime utcNow,
        CancellationToken ct)
    {
        var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly, ct).ConfigureAwait(false);
        var payload = await FetchFormPayloadAsync(questionnaire.ExternalResourceId!, token, ct).ConfigureAwait(false);
        var remoteResponses = payload.Responses;
        foreach (var item in questionnaire.Questions.Where(q => !string.IsNullOrWhiteSpace(q.ExternalQuestionId)))
        {
            var remote = payload.Questions.SingleOrDefault(q => q.ExternalQuestionId == item.ExternalQuestionId);
            if (remote is null || QuestionnaireClassification.Label(remote.QuestionText) != QuestionnaireClassification.Label(item.QuestionText)
                || remote.MappedQuestionType != item.QuestionType
                || !remote.OptionLabels.SequenceEqual(item.Options.OrderBy(o => o.DisplayOrder).Select(o => o.Label)))
                throw new InvalidOperationException("The external definition differs from the connected question mapping. Review its structure before importing more responses.");
        }
        CheckCollectionActor(questionnaire.ResearcherId);

        var questionMap = questionnaire.Questions
            .Where(q => !string.IsNullOrWhiteSpace(q.ExternalQuestionId))
            .ToDictionary(q => q.ExternalQuestionId!, StringComparer.Ordinal);

        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        var (added, updated, protectedOverrides, _) = UpsertRemoteResponses(
            db, questionnaire, questionMap, remoteResponses, null, utcNow);

        // Full reconciliation: flag locally stored Google responses that disappeared remotely (NEVER silently delete!).
        var remoteIdSet = remoteResponses.Select(r => r.ExternalResponseId).Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        var flaggedDeleted = 0;
        foreach (var local in questionnaire.Respondents.Where(r => !string.IsNullOrWhiteSpace(r.ExternalResponseId)
            && r.ExternalSourceResourceId == questionnaire.ExternalResourceId))
        {
            var missingRemotely = !remoteIdSet.Contains(local.ExternalResponseId!);
            if (missingRemotely && !local.IsRemoteDeletedPendingReview)
            {
                local.IsRemoteDeletedPendingReview = true;
                flaggedDeleted++;
            }
            else if (!missingRemotely && local.IsRemoteDeletedPendingReview)
            {
                local.IsRemoteDeletedPendingReview = false;
            }
        }

        var warnings = new List<string>();
        if (protectedOverrides > 0)
            warnings.Add($"{protectedOverrides} researcher-cleaned value(s) were preserved instead of being overwritten by updated remote answers.");
        if (flaggedDeleted > 0)
            warnings.Add($"{flaggedDeleted} local response(s) were not found in Google Forms and were flagged for review (not deleted).");

        QuestionnaireWorkbenchService.FlagPotentialDuplicateRespondents(questionnaire);

        if (added > 0 || updated > 0 || flaggedDeleted > 0)
        {
            questionnaire.DatasetRevision++;
            var rev = new QuestionnaireDatasetRevision
            {
                Id = Guid.NewGuid(),
                QuestionnaireId = questionnaire.Id,
                RevisionNumber = questionnaire.DatasetRevision,
                SourceType = DatasetSourceType.GoogleForms,
                ExternalResourceId = questionnaire.ExternalResourceId,
                ImportedRowCount = added + updated,
                Summary = $"Synchronised Google Forms: +{added} new, {updated} updated, {flaggedDeleted} flagged for review.",
                CreatedUtc = utcNow
            };
            questionnaire.Revisions.Add(rev);
            db.QuestionnaireDatasetRevisions.Add(rev);
        }

        questionnaire.LastSyncedUtc = utcNow;
        questionnaire.LastSyncStatus = "Synced";
        questionnaire.LastSyncError = null;
        questionnaire.UpdatedUtc = utcNow;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(questionnaire.WorkspaceId);

        return new ResponseSyncOutcome(true, questionnaire.Id, questionnaire.DatasetRevision, added, updated,
            protectedOverrides, flaggedDeleted, questionnaire.Respondents.Count, false, warnings, null, utcNow);
    }

    private async Task<ResponseSyncOutcome> RefreshGoogleSheetInternalAsync(
        ScholarDbContext db,
        ResearchQuestionnaire questionnaire,
        DateTime utcNow,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(questionnaire.ExternalRowIdentityColumn))
        {
            return new ResponseSyncOutcome(
                Succeeded: false,
                QuestionnaireId: questionnaire.Id,
                NewDatasetRevision: questionnaire.DatasetRevision,
                NewResponsesAdded: 0,
                ExistingResponsesUpdated: 0,
                ProtectedCleanedOverrides: 0,
                RemoteDeletedFlaggedForReview: 0,
                TotalResponsesAfterSync: questionnaire.Respondents.Count,
                RequiresReconciliationPreview: true,
                Warnings: ["No stable row identity column is configured for this Google Sheet. Open Import Preview to reconcile rows safely instead of assuming row positions are permanent respondent IDs."],
                ErrorMessage: "Reconciliation preview required because this Google Sheet has no configured unique row identity column.",
                SyncedUtc: utcNow);
        }

        var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.SheetsReadOnly, ct).ConfigureAwait(false);
        var sheetTitle = questionnaire.SourceWorksheetName ?? "Sheet1";
        var range = questionnaire.ExternalRange ?? "A1:ZZ5000";
        var rows = UseJavaBackendProxy
            ? (await FetchSpreadsheetPayloadAsync(questionnaire.ExternalResourceId!, sheetTitle, range, token, ct).ConfigureAwait(false)).Rows
            : await FetchSheetValuesAsync(questionnaire.ExternalResourceId!, sheetTitle, range, token, ct).ConfigureAwait(false);

        if (rows.Count == 0)
        {
            return new ResponseSyncOutcome(false, questionnaire.Id, questionnaire.DatasetRevision, 0, 0, 0, 0,
                questionnaire.Respondents.Count, true, ["Remote worksheet is empty."], "Remote worksheet returned no rows.", utcNow);
        }

        var headerRow = rows[0];
        var rowIdColIdx = FindRowIdentityColumnIndex(headerRow, questionnaire.ExternalRowIdentityColumn);
        if (rowIdColIdx < 0)
        {
            return new ResponseSyncOutcome(false, questionnaire.Id, questionnaire.DatasetRevision, 0, 0, 0, 0,
                questionnaire.Respondents.Count, true,
                [$"Configured row identity column '{questionnaire.ExternalRowIdentityColumn}' was not found in the remote sheet headers (schema changed). Open Import Preview to reconcile."],
                $"Schema change detected: column '{questionnaire.ExternalRowIdentityColumn}' is missing.", utcNow);
        }

        // Map sheet columns back to existing questions by OriginalColumnHeader or QuestionText.
        var questionByColIdx = new Dictionary<int, QuestionnaireQuestion>();
        for (var c = 0; c < headerRow.Count; c++)
        {
            var hdr = headerRow[c]?.Trim();
            if (string.IsNullOrWhiteSpace(hdr)) continue;
            var match = questionnaire.Questions.FirstOrDefault(q =>
                (!string.IsNullOrWhiteSpace(q.OriginalColumnHeader) && q.OriginalColumnHeader.Equals(hdr, StringComparison.OrdinalIgnoreCase)) ||
                q.QuestionText.Equals(hdr, StringComparison.OrdinalIgnoreCase));
            if (match is not null) questionByColIdx[c] = match;
        }

        var remoteRows = BuildRemoteResponsesFromSheetRows(rows, 0, rowIdColIdx, null, questionByColIdx, utcNow);
        var qByKey = questionByColIdx.Values.ToDictionary(q => q.Id.ToString("N"), StringComparer.Ordinal);

        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var (added, updated, protectedOverrides, _) = UpsertRemoteResponses(db, questionnaire, qByKey, remoteRows, null, utcNow);

        var remoteIdSet = remoteRows.Select(r => r.ExternalResponseId).Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        var flaggedDeleted = 0;
        foreach (var local in questionnaire.Respondents.Where(r => !string.IsNullOrWhiteSpace(r.ExternalResponseId)))
        {
            if (!remoteIdSet.Contains(local.ExternalResponseId!) && !local.IsRemoteDeletedPendingReview)
            {
                local.IsRemoteDeletedPendingReview = true;
                flaggedDeleted++;
            }
        }

        var warnings = new List<string>();
        if (protectedOverrides > 0) warnings.Add($"{protectedOverrides} researcher-cleaned value(s) preserved.");
        if (flaggedDeleted > 0) warnings.Add($"{flaggedDeleted} local row(s) missing remotely flagged for review (not deleted).");

        QuestionnaireWorkbenchService.FlagPotentialDuplicateRespondents(questionnaire);

        if (added > 0 || updated > 0 || flaggedDeleted > 0)
        {
            questionnaire.DatasetRevision++;
            var rev = new QuestionnaireDatasetRevision
            {
                Id = Guid.NewGuid(),
                QuestionnaireId = questionnaire.Id,
                RevisionNumber = questionnaire.DatasetRevision,
                SourceType = DatasetSourceType.GoogleSheets,
                ExternalResourceId = questionnaire.ExternalResourceId,
                WorksheetName = sheetTitle,
                ImportedRowCount = added + updated,
                Summary = $"Synchronised Google Sheets '{sheetTitle}': +{added} new, {updated} updated, {flaggedDeleted} flagged for review.",
                CreatedUtc = utcNow
            };
            questionnaire.Revisions.Add(rev);
            db.QuestionnaireDatasetRevisions.Add(rev);
        }

        questionnaire.LastSyncedUtc = utcNow;
        questionnaire.LastSyncStatus = "Synced";
        questionnaire.LastSyncError = null;
        questionnaire.UpdatedUtc = utcNow;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(questionnaire.WorkspaceId);

        return new ResponseSyncOutcome(true, questionnaire.Id, questionnaire.DatasetRevision, added, updated,
            protectedOverrides, flaggedDeleted, questionnaire.Respondents.Count, false, warnings, null, utcNow);
    }

    private sealed record RemoteResponseRecord(
        string? ExternalResponseId,
        DateTime? SubmittedUtc,
        Dictionary<string, string?> AnswersByQuestionKey);

    private static (int Added, int Updated, int ProtectedOverrides, int Warnings) UpsertRemoteResponses(
        ScholarDbContext db,
        ResearchQuestionnaire questionnaire,
        Dictionary<string, QuestionnaireQuestion> questionMap,
        List<RemoteResponseRecord> remoteResponses,
        string? contributorLabel,
        DateTime utcNow)
    {
        var sourceId = questionnaire.ExternalResourceId;
        var imports = questionnaire.Revisions.Where(r => r.ImportedRowCount > 0).ToArray();
        var legacySourceUnambiguous = imports.Length > 0 && imports.All(r => r.ExternalResourceId == sourceId && r.SourceType == questionnaire.SourceType);
        if (legacySourceUnambiguous)
            foreach (var legacy in questionnaire.Respondents.Where(r => r.ExternalSourceResourceId is null && r.ExternalResponseId is not null))
                legacy.ExternalSourceResourceId = sourceId;
        var existingByExtId = questionnaire.Respondents
            .Where(r => !string.IsNullOrWhiteSpace(r.ExternalResponseId) && r.ExternalSourceResourceId == sourceId)
            .ToDictionary(r => r.ExternalResponseId!, StringComparer.Ordinal);
        var usedCodes = questionnaire.Respondents.Select(r => r.RespondentCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextSeq = questionnaire.Respondents.Count + 1;

        var added = 0;
        var updated = 0;
        var protectedOverrides = 0;
        var warningCount = 0;

        foreach (var remote in remoteResponses)
        {
            if (questionnaire.Respondents.Any(r => r.ExternalSourceResourceId is null && r.ExternalResponseId == remote.ExternalResponseId))
                throw new InvalidOperationException("Legacy response provenance is ambiguous across imports. Review source identities before reconciliation; existing rows were retained.");
            QuestionnaireRespondent? respondent = null;
            var isUpdate = !string.IsNullOrWhiteSpace(remote.ExternalResponseId) &&
                           existingByExtId.TryGetValue(remote.ExternalResponseId!, out respondent);

            if (!isUpdate || respondent is null)
            {
                string code;
                do { code = $"R-{nextSeq++:D3}"; } while (!usedCodes.Add(code));

                respondent = new QuestionnaireRespondent
                {
                    Id = Guid.NewGuid(),
                    QuestionnaireId = questionnaire.Id,
                    RespondentCode = code,
                    ExternalResponseId = remote.ExternalResponseId,
                    ExternalSourceResourceId = sourceId,
                    SubmittedTimestampUtc = remote.SubmittedUtc ?? utcNow,
                    ExternalLastSubmittedUtc = remote.SubmittedUtc,
                    ContributorLabel = Truncate(contributorLabel, 160),
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                questionnaire.Respondents.Add(respondent);
                db.QuestionnaireRespondents.Add(respondent);
                var revisionNumber = questionnaire.DatasetRevision + 1;
                var instrument = db.QuestionnaireInstrumentRevisions.Local.FirstOrDefault(r => r.QuestionnaireId == questionnaire.Id && r.RevisionNumber == revisionNumber)
                    ?? db.QuestionnaireInstrumentRevisions.FirstOrDefault(r => r.QuestionnaireId == questionnaire.Id && r.RevisionNumber == revisionNumber);
                if (instrument is null)
                {
                    instrument = QuestionnaireWorkbenchService.CaptureInstrument(questionnaire, questionnaire.ResearcherId,
                        "Connected external collection structure for newly retrieved responses", utcNow, revisionNumber);
                    db.QuestionnaireInstrumentRevisions.Add(instrument);
                }
                respondent.InstrumentRevisionId = instrument.Id;
                if (!string.IsNullOrWhiteSpace(remote.ExternalResponseId))
                {
                    existingByExtId[remote.ExternalResponseId!] = respondent;
                }
                added++;
            }

            var existingValsByQ = respondent.Values.ToDictionary(v => v.QuestionId);
            var priorValues = System.Text.Json.JsonSerializer.Serialize(new { respondent.Id, respondent.ExternalResponseId,
                respondent.ExternalSourceResourceId, respondent.ExternalLastSubmittedUtc,
                Values = respondent.Values.Select(v => new { v.QuestionId, v.RawValue, v.CleanedValue, v.HasUserCleanedOverride, v.SyncConflictNote }) });
            var anyCellChanged = false;

            foreach (var (extQKey, question) in questionMap)
            {
                remote.AnswersByQuestionKey.TryGetValue(extQKey, out var rawAnswer);
                if (rawAnswer?.Length > QuestionnaireResponseValue.MaxValueLength)
                    throw new InvalidOperationException("An external answer exceeds supported canonical storage. No partial batch or truncated value was accepted; review the source or use the publication collection's quarantine workflow.");
                var rawTrimmed = rawAnswer;
                var (cleaned, isMissing, warn) = QuestionnaireWorkbenchService.ValidateAndCleanValue(question, rawTrimmed, null);
                if (!string.IsNullOrWhiteSpace(warn)) warningCount++;

                if (existingValsByQ.TryGetValue(question.Id, out var existingVal))
                {
                    if (!string.Equals(existingVal.RawValue, rawTrimmed, StringComparison.Ordinal))
                    {
                        existingVal.RawValue = rawTrimmed;
                        existingVal.IsMissing = isMissing;
                        existingVal.ValidationWarning = warn;
                        existingVal.UpdatedUtc = utcNow;
                        anyCellChanged = true;

                        if (existingVal.HasUserCleanedOverride)
                        {
                            // Protect researcher-cleaned value — never overwrite silently!
                            existingVal.SyncConflictNote = $"Remote source changed on {utcNow:yyyy-MM-dd}; the separate researcher-cleaned value was preserved for review.";
                            protectedOverrides++;
                        }
                        else
                        {
                            existingVal.CleanedValue = cleaned;
                        }
                    }
                }
                else
                {
                    var val = new QuestionnaireResponseValue
                    {
                        Id = Guid.NewGuid(),
                        RespondentId = respondent.Id,
                        QuestionId = question.Id,
                        RawValue = rawTrimmed,
                        CleanedValue = cleaned,
                        IsMissing = isMissing,
                        ValidationWarning = warn,
                        UpdatedUtc = utcNow
                    };
                    respondent.Values.Add(val);
                    db.QuestionnaireResponseValues.Add(val);
                }
            }

            if (isUpdate && (anyCellChanged || remote.SubmittedUtc != respondent.ExternalLastSubmittedUtc))
            {
                respondent.ExternalLastSubmittedUtc = remote.SubmittedUtc ?? respondent.ExternalLastSubmittedUtc;
                respondent.UpdatedUtc = utcNow;
                updated++;
            }
            if (!isUpdate || anyCellChanged)
                db.GoogleResponseRevisions.Add(new() { Id = Guid.NewGuid(), ResearcherId = questionnaire.ResearcherId, WorkspaceId = questionnaire.WorkspaceId,
                    QuestionnaireId = questionnaire.Id, RespondentId = respondent.Id, ExternalResponseId = remote.ExternalResponseId, SourceResourceId = sourceId ?? "Legacy source unavailable",
                    Reason = isUpdate ? "Prior connected-source response before update" : "Initial connected-source response", CreatedUtc = utcNow,
                    SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new { Previous = isUpdate ? priorValues : null,
                        Incoming = questionMap.Keys.ToDictionary(key => key, key => remote.AnswersByQuestionKey.GetValueOrDefault(key)) }) });
        }

        return (added, updated, protectedOverrides, warningCount);
    }

    private sealed record FetchedFormPayload(
        string Title,
        string? Description,
        string? RevisionId,
        string? LinkedSheetId,
        List<string> Sections,
        List<string> GuidanceItems,
        List<GoogleFormQuestionPreviewDto> Questions,
        List<string> Warnings,
        List<RemoteResponseRecord> Responses,
        string? FormStructureError);

    private async Task<FetchedFormPayload> FetchFormPayloadAsync(string formId, string accessToken, CancellationToken ct)
    {
        if (UseJavaBackendProxy && javaBackendOptions!.TryGetValidatedBaseUri(out var baseUri, out _))
        {
            var url = JavaIntegrationBackendOptions.BuildEndpointUri(baseUri!, $"/api/v1/integrations/google/desktop/forms/raw?link={Uri.EscapeDataString(formId)}").ToString();
            var json = await SendGoogleGetAsync(url, accessToken, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var formEl = root.TryGetProperty("form", out var f) ? f : root;
            var parsed = ParseFormStructure(formEl);
            var revisionId = root.TryGetProperty("revisionId", out var rv) && !string.IsNullOrWhiteSpace(rv.GetString())
                ? rv.GetString() : parsed.RevisionId;
            var linkedSheetId = root.TryGetProperty("linkedSheetId", out var ls) && !string.IsNullOrWhiteSpace(ls.GetString())
                ? ls.GetString() : parsed.LinkedSheetId;
            var formStructureError = root.TryGetProperty("formStructureError", out var fse) ? fse.GetString() : null;
            var responses = root.TryGetProperty("responses", out var respArr)
                ? ParseFormResponsesArray(respArr)
                : [];
            return new FetchedFormPayload(
                parsed.Title, parsed.Description, revisionId, linkedSheetId,
                parsed.Sections, parsed.GuidanceItems, parsed.Questions, parsed.Warnings, responses, formStructureError);
        }

        var direct = await FetchFormStructureAsync(formId, accessToken, ct).ConfigureAwait(false);
        var directResponses = await FetchAllFormResponsesAsync(formId, accessToken, ct).ConfigureAwait(false);
        return new FetchedFormPayload(
            direct.Title, direct.Description, direct.RevisionId, direct.LinkedSheetId,
            direct.Sections, direct.GuidanceItems, direct.Questions, direct.Warnings, directResponses, null);
    }

    private async Task<(string Title, List<GoogleSheetTabDto> Tabs, GoogleSheetTabDto? SelectedTab, List<List<string>> Rows)>
        FetchSpreadsheetPayloadAsync(string spreadsheetId, string? worksheetTitle, string effectiveRange, string accessToken, CancellationToken ct)
    {
        if (UseJavaBackendProxy && javaBackendOptions!.TryGetValidatedBaseUri(out var baseUri, out _))
        {
            var rel = $"/api/v1/integrations/google/desktop/sheets/raw?link={Uri.EscapeDataString(spreadsheetId)}&range={Uri.EscapeDataString(effectiveRange)}";
            if (!string.IsNullOrWhiteSpace(worksheetTitle))
            {
                rel += $"&worksheet={Uri.EscapeDataString(worksheetTitle.Trim())}";
            }
            var url = JavaIntegrationBackendOptions.BuildEndpointUri(baseUri!, rel).ToString();

            var json = await SendGoogleGetAsync(url, accessToken, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var metaEl = root.TryGetProperty("metadata", out var m) ? m : root;
            var (title, tabs) = ParseSpreadsheetMetadata(metaEl);
            var selectedTitle = root.TryGetProperty("selectedWorksheetTitle", out var st) ? st.GetString() : worksheetTitle;
            var selectedTab = !string.IsNullOrWhiteSpace(selectedTitle)
                ? tabs.FirstOrDefault(t => string.Equals(t.Title, selectedTitle, StringComparison.OrdinalIgnoreCase)) ?? tabs.FirstOrDefault()
                : tabs.FirstOrDefault();
            var valuesEl = root.TryGetProperty("values", out var v) ? v : default;
            var rows = valuesEl.ValueKind == JsonValueKind.Object ? ParseSheetValues(valuesEl) : [];
            return (title, tabs, selectedTab, rows);
        }

        var (directTitle, directTabs) = await FetchSpreadsheetMetadataAsync(spreadsheetId, accessToken, ct).ConfigureAwait(false);
        if (directTabs.Count == 0)
        {
            return (directTitle, directTabs, null, []);
        }

        var directTab = !string.IsNullOrWhiteSpace(worksheetTitle)
            ? directTabs.FirstOrDefault(t => string.Equals(t.Title, worksheetTitle, StringComparison.OrdinalIgnoreCase)) ?? directTabs[0]
            : directTabs[0];
        var directRows = await FetchSheetValuesAsync(spreadsheetId, directTab.Title, effectiveRange, accessToken, ct).ConfigureAwait(false);
        return (directTitle, directTabs, directTab, directRows);
    }

    private async Task<(string Title, string? Description, string? RevisionId, string? LinkedSheetId, List<string> Sections, List<string> GuidanceItems, List<GoogleFormQuestionPreviewDto> Questions, List<string> Warnings)>
        FetchFormStructureAsync(string formId, string accessToken, CancellationToken ct)
    {
        var json = await SendGoogleGetAsync($"{FormsApiBase}/{Uri.EscapeDataString(formId)}", accessToken, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        return ParseFormStructure(doc.RootElement);
    }

    private static (string Title, string? Description, string? RevisionId, string? LinkedSheetId, List<string> Sections, List<string> GuidanceItems, List<GoogleFormQuestionPreviewDto> Questions, List<string> Warnings)
        ParseFormStructure(JsonElement root)
    {
        var title = "Untitled Google Form";
        string? description = null;
        if (root.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object)
        {
            if (info.TryGetProperty("title", out var t) && !string.IsNullOrWhiteSpace(t.GetString())) title = t.GetString()!.Trim();
            else if (info.TryGetProperty("documentTitle", out var dt) && !string.IsNullOrWhiteSpace(dt.GetString())) title = dt.GetString()!.Trim();
            if (info.TryGetProperty("description", out var d)) description = d.GetString();
        }

        var revisionId = root.TryGetProperty("revisionId", out var rv) ? rv.GetString() : null;
        var linkedSheetId = root.TryGetProperty("linkedSheetId", out var ls) ? ls.GetString() : null;

        var questions = new List<GoogleFormQuestionPreviewDto>();
        var warnings = new List<string>();
        var sections = new List<string>();
        var guidanceItems = new List<string>();
        var currentSection = "Section 1";
        var nonQuestionMediaCount = 0;

        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var itemTitle = item.TryGetProperty("title", out var it) ? it.GetString()?.Trim() ?? string.Empty : string.Empty;
                var itemDesc = item.TryGetProperty("description", out var idesc) ? idesc.GetString()?.Trim() : null;

                if (item.TryGetProperty("pageBreakItem", out _) || item.TryGetProperty("sectionHeaderItem", out _))
                {
                    if (!string.IsNullOrWhiteSpace(itemTitle))
                    {
                        currentSection = itemTitle;
                        if (!sections.Contains(currentSection, StringComparer.OrdinalIgnoreCase))
                            sections.Add(currentSection);
                    }
                    if (!string.IsNullOrWhiteSpace(itemDesc))
                    {
                        guidanceItems.Add($"{currentSection}: {itemDesc}");
                    }
                    continue;
                }

                if (item.TryGetProperty("textItem", out _))
                {
                    var text = string.IsNullOrWhiteSpace(itemDesc) ? itemTitle : $"{itemTitle}: {itemDesc}";
                    if (!string.IsNullOrWhiteSpace(text)) guidanceItems.Add(text);
                    continue;
                }

                if (item.TryGetProperty("imageItem", out _) || item.TryGetProperty("videoItem", out _))
                {
                    nonQuestionMediaCount++;
                    continue;
                }

                if (item.TryGetProperty("questionItem", out var qItem) && qItem.TryGetProperty("question", out var qObj))
                {
                    if (!sections.Contains(currentSection, StringComparer.OrdinalIgnoreCase))
                        sections.Add(currentSection);
                    questions.Add(ParseSingleGoogleQuestion(qObj, itemTitle, currentSection, externalGroupTitle: null));
                }
                else if (item.TryGetProperty("questionGroupItem", out var groupItem) &&
                         groupItem.TryGetProperty("questions", out var groupQuestions) &&
                         groupQuestions.ValueKind == JsonValueKind.Array)
                {
                    if (!sections.Contains(currentSection, StringComparer.OrdinalIgnoreCase))
                        sections.Add(currentSection);

                    // Expand grid questions into mapped variables while preserving parent grid title!
                    var gridOptions = new List<string>();
                    var gridType = QuestionnaireQuestionType.SingleChoice;
                    if (groupItem.TryGetProperty("grid", out var grid) && grid.TryGetProperty("columns", out var cols))
                    {
                        var colType = cols.TryGetProperty("type", out var ctEl) ? ctEl.GetString() : "RADIO";
                        gridType = string.Equals(colType, "CHECKBOX", StringComparison.OrdinalIgnoreCase)
                            ? QuestionnaireQuestionType.MultipleChoice
                            : QuestionnaireQuestionType.SingleChoice;
                        if (cols.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var o in opts.EnumerateArray())
                                if (o.TryGetProperty("value", out var v) && !string.IsNullOrWhiteSpace(v.GetString()))
                                    gridOptions.Add(v.GetString()!.Trim());
                        }
                    }

                    foreach (var rowQ in groupQuestions.EnumerateArray())
                    {
                        var qId = rowQ.TryGetProperty("questionId", out var qidEl) ? qidEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                        var rowTitle = rowQ.TryGetProperty("rowQuestion", out var rq) && rq.TryGetProperty("title", out var rt)
                            ? rt.GetString()?.Trim() ?? "Grid Row"
                            : "Grid Row";
                        var required = rowQ.TryGetProperty("required", out var reqEl) && reqEl.ValueKind == JsonValueKind.True;
                        var combinedText = string.IsNullOrWhiteSpace(itemTitle) ? rowTitle : $"{itemTitle} — {rowTitle}";
                        var isPii = IsLikelyPiiQuestion(combinedText);

                        questions.Add(new GoogleFormQuestionPreviewDto(
                            ExternalQuestionId: qId,
                            SectionTitle: currentSection,
                            ExternalGroupTitle: string.IsNullOrWhiteSpace(itemTitle) ? "Grid Question" : itemTitle,
                            QuestionText: combinedText,
                            MappedQuestionType: gridType,
                            IsRequired: required,
                            OptionLabels: gridOptions,
                            ScaleMin: null, ScaleMax: null, ScaleMinLabel: null, ScaleMaxLabel: null,
                            IsUnsupportedType: false, UnsupportedTypeNote: null,
                            IsPotentialPiiField: isPii,
                            IncludeByDefault: !isPii));
                    }
                }
            }
        }

        if (nonQuestionMediaCount > 0)
        {
            warnings.Add($"{nonQuestionMediaCount} non-question media item(s) (image/video) were excluded from analytical variables.");
        }

        return (title, description, revisionId, linkedSheetId, sections, guidanceItems, questions, warnings);
    }

    private static GoogleFormQuestionPreviewDto ParseSingleGoogleQuestion(
        JsonElement qObj,
        string itemTitle,
        string currentSection,
        string? externalGroupTitle)
    {
        var qId = qObj.TryGetProperty("questionId", out var idEl) ? idEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
        var required = qObj.TryGetProperty("required", out var reqEl) && reqEl.ValueKind == JsonValueKind.True;
        var text = string.IsNullOrWhiteSpace(itemTitle) ? $"Question {qId}" : itemTitle;
        var isPii = IsLikelyPiiQuestion(text);

        var mappedType = QuestionnaireQuestionType.OpenEndedText;
        var options = new List<string>();
        int? scaleMin = null, scaleMax = null;
        string? scaleMinLabel = null, scaleMaxLabel = null;
        var isUnsupported = false;
        string? unsupportedNote = null;

        if (qObj.TryGetProperty("choiceQuestion", out var cq))
        {
            var cType = cq.TryGetProperty("type", out var t) ? t.GetString() : "RADIO";
            if (cq.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
            {
                foreach (var o in opts.EnumerateArray())
                    if (o.TryGetProperty("value", out var v) && !string.IsNullOrWhiteSpace(v.GetString()))
                        options.Add(v.GetString()!.Trim());
            }

            if (string.Equals(cType, "CHECKBOX", StringComparison.OrdinalIgnoreCase))
            {
                mappedType = QuestionnaireQuestionType.MultipleChoice;
            }
            else if (options.Count == 2 &&
                     options.Any(o => o.Equals("Yes", StringComparison.OrdinalIgnoreCase)) &&
                     options.Any(o => o.Equals("No", StringComparison.OrdinalIgnoreCase)))
            {
                mappedType = QuestionnaireQuestionType.YesNo;
            }
            else
            {
                mappedType = QuestionnaireQuestionType.SingleChoice;
            }
        }
        else if (qObj.TryGetProperty("scaleQuestion", out var sq))
        {
            mappedType = QuestionnaireQuestionType.LikertScale;
            scaleMin = sq.TryGetProperty("low", out var lo) && lo.TryGetInt32(out var lVal) ? lVal : 1;
            scaleMax = sq.TryGetProperty("high", out var hi) && hi.TryGetInt32(out var hVal) ? hVal : 5;
            scaleMinLabel = sq.TryGetProperty("lowLabel", out var ll) ? ll.GetString() : null;
            scaleMaxLabel = sq.TryGetProperty("highLabel", out var hl) ? hl.GetString() : null;
            for (var n = scaleMin.Value; n <= scaleMax.Value; n++) options.Add(n.ToString(CultureInfo.InvariantCulture));
        }
        else if (qObj.TryGetProperty("dateQuestion", out _))
        {
            mappedType = QuestionnaireQuestionType.Date;
        }
        else if (qObj.TryGetProperty("textQuestion", out _))
        {
            mappedType = text.Contains("age", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("how many", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("minutes", StringComparison.OrdinalIgnoreCase) ||
                         text.Contains("count", StringComparison.OrdinalIgnoreCase)
                ? QuestionnaireQuestionType.Numeric
                : QuestionnaireQuestionType.OpenEndedText;
        }
        else if (qObj.TryGetProperty("fileUploadQuestion", out _))
        {
            isUnsupported = true;
            unsupportedNote = "Google Forms fileUploadQuestion preserved as reference text (file binaries are not downloaded automatically).";
        }
        else if (qObj.TryGetProperty("timeQuestion", out _))
        {
            isUnsupported = true;
            unsupportedNote = "Google Forms timeQuestion preserved as open-ended text.";
        }
        else if (qObj.TryGetProperty("ratingQuestion", out var rq))
        {
            mappedType = QuestionnaireQuestionType.LikertScale;
            scaleMin = 1;
            scaleMax = rq.TryGetProperty("ratingScaleLevel", out var rsl) && rsl.TryGetInt32(out var maxRating) && maxRating is >= 2 and <= 10
                ? maxRating
                : 5;
            for (var n = scaleMin.Value; n <= scaleMax.Value; n++) options.Add(n.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            isUnsupported = true;
            unsupportedNote = "Unrecognized Google Forms question type preserved as open-ended text for manual review.";
        }

        return new GoogleFormQuestionPreviewDto(
            qId, currentSection, externalGroupTitle, text, mappedType, required, options,
            scaleMin, scaleMax, scaleMinLabel, scaleMaxLabel, isUnsupported, unsupportedNote, isPii, !isPii);
    }

    private async Task<List<RemoteResponseRecord>> FetchAllFormResponsesAsync(
        string formId,
        string accessToken,
        CancellationToken ct)
    {
        var all = new List<RemoteResponseRecord>();
        string? pageToken = null;
        var pageSafety = 0;
        var seenPageTokens = new HashSet<string>(StringComparer.Ordinal);

        do
        {
            ct.ThrowIfCancellationRequested();
            var url = $"{FormsApiBase}/{Uri.EscapeDataString(formId)}/responses?pageSize=200";
            if (!string.IsNullOrWhiteSpace(pageToken))
            {
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";
            }

            var json = await SendGoogleGetAsync(url, accessToken, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("responses", out var respArr) && respArr.ValueKind == JsonValueKind.Array)
            {
                all.AddRange(ParseFormResponsesArray(respArr));
            }

            pageToken = root.TryGetProperty("nextPageToken", out var npt) ? npt.GetString() : null;
            pageSafety++;
            if (!string.IsNullOrWhiteSpace(pageToken) && (!seenPageTokens.Add(pageToken) || pageSafety >= 200))
                throw new InvalidOperationException("Google response pagination did not complete safely. No partial response reconciliation was accepted.");
        }
        while (!string.IsNullOrWhiteSpace(pageToken) && pageSafety < 200);

        return all;
    }

    private static List<RemoteResponseRecord> ParseFormResponsesArray(JsonElement respArr)
    {
        var list = new List<RemoteResponseRecord>();
        if (respArr.ValueKind != JsonValueKind.Array) return list;

        foreach (var r in respArr.EnumerateArray())
        {
            var respId = r.TryGetProperty("responseId", out var rid) ? rid.GetString() : null;
            DateTime? submittedUtc = null;
            if (r.TryGetProperty("lastSubmittedTime", out var lst) && DateTime.TryParse(lst.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedLast))
                submittedUtc = parsedLast;
            else if (r.TryGetProperty("createTime", out var crt) && DateTime.TryParse(crt.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedCreate))
                submittedUtc = parsedCreate;

            var answers = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (r.TryGetProperty("answers", out var ansObj) && ansObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in ansObj.EnumerateObject())
                {
                    var qId = prop.Name;
                    if (prop.Value.TryGetProperty("textAnswers", out var ta) &&
                        ta.TryGetProperty("answers", out var arr) &&
                        arr.ValueKind == JsonValueKind.Array)
                    {
                        var vals = arr.EnumerateArray()
                            .Select(a => a.TryGetProperty("value", out var v) ? v.GetString() : null)
                            .Where(s => s is not null)
                            .ToList();
                        answers[qId] = vals.Count == 0 ? null : string.Join("; ", vals);
                    }
                }
            }

            list.Add(new RemoteResponseRecord(respId, submittedUtc, answers));
        }

        return list;
    }

    private async Task<(string Title, List<GoogleSheetTabDto> Tabs)> FetchSpreadsheetMetadataAsync(
        string spreadsheetId,
        string accessToken,
        CancellationToken ct)
    {
        var url = $"{SheetsApiBase}/{Uri.EscapeDataString(spreadsheetId)}?fields=properties.title,sheets.properties(sheetId,title,gridProperties)";
        var json = await SendGoogleGetAsync(url, accessToken, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        return ParseSpreadsheetMetadata(doc.RootElement);
    }

    private static (string Title, List<GoogleSheetTabDto> Tabs) ParseSpreadsheetMetadata(JsonElement root)
    {

        var title = root.TryGetProperty("properties", out var props) && props.TryGetProperty("title", out var t) && !string.IsNullOrWhiteSpace(t.GetString())
            ? t.GetString()!.Trim()
            : "Google Spreadsheet";

        var tabs = new List<GoogleSheetTabDto>();
        if (root.TryGetProperty("sheets", out var sheets) && sheets.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in sheets.EnumerateArray())
            {
                if (!s.TryGetProperty("properties", out var sp)) continue;
                var sheetId = sp.TryGetProperty("sheetId", out var sid) ? sid.ToString() : "0";
                var sheetTitle = sp.TryGetProperty("title", out var st) ? st.GetString() ?? "Sheet1" : "Sheet1";
                var rows = sp.TryGetProperty("gridProperties", out var gp) && gp.TryGetProperty("rowCount", out var rc) ? rc.GetInt32() : 0;
                var cols = sp.TryGetProperty("gridProperties", out var gp2) && gp2.TryGetProperty("columnCount", out var cc) ? cc.GetInt32() : 0;
                tabs.Add(new GoogleSheetTabDto(sheetId, sheetTitle, rows, cols));
            }
        }

        return (title, tabs);
    }

    private async Task<List<List<string>>> FetchSheetValuesAsync(
        string spreadsheetId,
        string worksheetTitle,
        string range,
        string accessToken,
        CancellationToken ct)
    {
        var a1 = $"'{worksheetTitle.Replace("'", "''")}'!{range}";
        var url = $"{SheetsApiBase}/{Uri.EscapeDataString(spreadsheetId)}/values/{Uri.EscapeDataString(a1)}?valueRenderOption=FORMATTED_VALUE&dateTimeRenderOption=FORMATTED_STRING";
        var json = await SendGoogleGetAsync(url, accessToken, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        return ParseSheetValues(doc.RootElement);
    }

    private static List<List<string>> ParseSheetValues(JsonElement root)
    {
        var rows = new List<List<string>>();
        if (root.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array)
        {
            foreach (var rowEl in values.EnumerateArray())
            {
                if (rowEl.ValueKind != JsonValueKind.Array) continue;
                rows.Add(rowEl.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.String ? c.GetString() ?? string.Empty : c.ToString()).ToList());
            }
        }

        return rows;
    }

    private async Task<string> SendGoogleGetAsync(string url, string accessToken, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (resp.IsSuccessStatusCode) return body;

        // Provider/back-end bodies can echo user data or credentials; diagnostics use status-specific fixed text.
        string? backendMsg = null;
        throw resp.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new UnauthorizedAccessException(backendMsg ?? "Google access token expired or was revoked. Please sign in with Google again."),
            HttpStatusCode.Forbidden => new UnauthorizedAccessException(backendMsg ?? "Google denied access (HTTP 403). Verify that the Google Forms/Sheets API is enabled and that your Google account has permission to view this resource."),
            HttpStatusCode.NotFound => new InvalidOperationException(backendMsg ?? "The requested Google Form or Spreadsheet was not found (HTTP 404). Check the link or ID."),
            HttpStatusCode.TooManyRequests => new InvalidOperationException(backendMsg ?? "Google API rate limit reached (HTTP 429). Wait a moment and try again."),
            _ => new InvalidOperationException(backendMsg ?? $"Google API returned HTTP {(int)resp.StatusCode}.")
        };
    }

    private static string? TryExtractBackendErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (doc.RootElement.TryGetProperty("message", out var m) && !string.IsNullOrWhiteSpace(m.GetString()))
                return m.GetString()!.Trim();
            if (doc.RootElement.TryGetProperty("detail", out var d) && !string.IsNullOrWhiteSpace(d.GetString()))
                return d.GetString()!.Trim();
        }
        catch { /* Non-JSON response */ }
        return null;
    }

    private static TabularImportPreviewResult BuildTabularPreviewFromRows(
        List<List<string>> rows,
        string title,
        string sheetTitle,
        int? headerRowIndex,
        IReadOnlyList<QuestionnaireQuestionDto>? existingQuestions)
    {
        if (rows.Count == 0)
        {
            return new TabularImportPreviewResult(false, null, title, null, DatasetSourceType.GoogleSheets, [sheetTitle], sheetTitle, 0, 0, [], [], [], "The selected Google Sheet range contains no rows.");
        }

        var hdrIdx = headerRowIndex.HasValue ? Math.Clamp(headerRowIndex.Value, 0, rows.Count - 1) : 0;
        var headerRow = rows[hdrIdx];
        var maxCols = rows.Max(r => r.Count);
        var dataRows = rows.Skip(hdrIdx + 1).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var columns = new List<TabularColumnSuggestionDto>(maxCols);

        for (var c = 0; c < maxCols; c++)
        {
            var raw = c < headerRow.Count && !string.IsNullOrWhiteSpace(headerRow[c]) ? headerRow[c].Trim() : $"Column {c + 1}";
            var count = seen.GetValueOrDefault(raw) + 1;
            seen[raw] = count;
            var isDup = count > 1;
            var norm = isDup ? $"{raw} ({count})" : raw;
            if (isDup) warnings.Add($"Duplicate column header \"{raw}\" disambiguated as \"{norm}\".");

            var vals = dataRows.Select(r => c < r.Count ? r[c]?.Trim() ?? string.Empty : string.Empty).ToList();
            var nonEmpty = vals.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            var lower = raw.ToLowerInvariant();
            var isMeta = lower is "timestamp" or "submitted at" or "response id" or "respondent id";

            var (qType, opts) = InferSimpleType(nonEmpty);
            var existingMatch = existingQuestions?.FirstOrDefault(q =>
                q.QuestionText.Equals(raw, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(q.OriginalColumnHeader) && q.OriginalColumnHeader.Equals(raw, StringComparison.OrdinalIgnoreCase)))?.Id;

            columns.Add(new TabularColumnSuggestionDto(
                c, raw, norm, isDup, isMeta, qType, opts, nonEmpty.Take(5).ToList(), vals.Count - nonEmpty.Count, existingMatch));
        }

        var previewRows = dataRows.Take(15)
            .Select(r => (IReadOnlyList<string>)Enumerable.Range(0, maxCols).Select(i => i < r.Count ? r[i] : string.Empty).ToList())
            .ToList();

        return new TabularImportPreviewResult(true, null, title, null, DatasetSourceType.GoogleSheets, [sheetTitle], sheetTitle, hdrIdx, dataRows.Count, columns, previewRows, warnings, null);
    }

    private static List<RemoteResponseRecord> BuildRemoteResponsesFromSheetRows(
        List<List<string>> allRows,
        int headerRowIndex,
        int rowIdColIdx,
        int? timestampColIdx,
        Dictionary<int, QuestionnaireQuestion> questionByColIdx,
        DateTime utcNow)
    {
        var list = new List<RemoteResponseRecord>();
        for (var r = headerRowIndex + 1; r < allRows.Count; r++)
        {
            var row = allRows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;

            var extId = rowIdColIdx >= 0 && rowIdColIdx < row.Count && !string.IsNullOrWhiteSpace(row[rowIdColIdx])
                ? row[rowIdColIdx].Trim()
                : null;

            DateTime? ts = null;
            if (timestampColIdx.HasValue && timestampColIdx.Value < row.Count &&
                DateTime.TryParse(row[timestampColIdx.Value], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedTs))
            {
                ts = parsedTs.ToUniversalTime();
            }

            var answers = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (colIdx, q) in questionByColIdx)
            {
                answers[q.Id.ToString("N")] = colIdx < row.Count ? row[colIdx] : null;
            }

            list.Add(new RemoteResponseRecord(extId, ts ?? utcNow, answers));
        }
        return list;
    }

    private static (QuestionnaireQuestionType Type, IReadOnlyList<string> Options) InferSimpleType(List<string> nonEmpty)
    {
        if (nonEmpty.Count == 0) return (QuestionnaireQuestionType.OpenEndedText, []);
        var distinct = nonEmpty.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.All(v => v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("no", StringComparison.OrdinalIgnoreCase)))
            return (QuestionnaireQuestionType.YesNo, ["Yes", "No"]);
        if (nonEmpty.All(v => double.TryParse(v, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _)))
            return (QuestionnaireQuestionType.Numeric, []);
        if (nonEmpty.All(v => DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
            return (QuestionnaireQuestionType.Date, []);
        if (distinct.Count is >= 2 and <= 8 && distinct.All(v => v.Length <= 60) && nonEmpty.Count >= 2)
            return (QuestionnaireQuestionType.SingleChoice, distinct);
        return (QuestionnaireQuestionType.OpenEndedText, []);
    }

    private static int FindRowIdentityColumnIndex(List<string> headerRow, string? rowIdentityColumnHeader)
    {
        if (string.IsNullOrWhiteSpace(rowIdentityColumnHeader)) return -1;
        for (var i = 0; i < headerRow.Count; i++)
        {
            if (string.Equals(headerRow[i]?.Trim(), rowIdentityColumnHeader.Trim(), StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static bool IsLikelyPiiQuestion(string text)
    {
        var lower = text.ToLowerInvariant();
        return PiiKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal));
    }

    private static string FormatFriendlyGoogleError(Exception ex, string serviceName) => ex switch
    {
        UnauthorizedAccessException => ex.Message,
        HttpRequestException => $"Could not reach {serviceName}. Check your internet connection and try again. Previously imported datasets remain available offline.",
        _ => ex.Message
    };

    private async Task<(Guid ResearcherId, bool IsArchived)> EnsureAuthorizedWorkspaceAsync(Guid workspaceId, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, ct).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var status = await db.Workspaces.AsNoTracking().Where(w => w.Id == workspaceId).Select(w => w.Status).FirstAsync(ct).ConfigureAwait(false);
        if (status == WorkspaceStatus.Archived)
            throw new InvalidOperationException("Archived workspaces are read-only.");
        return (currentUser.ResearcherId.Value, false);
    }

    private static Task<ResearchQuestionnaire?> LoadQuestionnaireGraphAsync(
        ScholarDbContext db,
        Guid workspaceId,
        Guid researcherId,
        Guid questionnaireId,
        CancellationToken ct) =>
        db.ResearchQuestionnaires
            .Include(q => q.Questions).ThenInclude(qn => qn.Options)
            .Include(q => q.Questions).ThenInclude(qn => qn.Mappings)
            .Include(q => q.Respondents).ThenInclude(r => r.Values)
            .Include(q => q.Revisions)
            .AsSplitQuery()
            .FirstOrDefaultAsync(q => q.Id == questionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == researcherId, ct);

    private static GoogleFormImportPreviewResult FailFormPreview(string error) =>
        new(false, null, null, null, null, 0, 0, 0, 0, [], [], error);

    private static GoogleSheetImportPreviewResult FailSheetPreview(string error) =>
        new(false, null, null, null, [], null, null, null, null, [], error);

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        return t.Length > maxLen ? t[..maxLen] : t;
    }
}
