using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class GoogleFormsAndSheetsService
{
    /// <summary>Rebuilds readiness from owner-scoped saved structure, never caller-supplied instrument JSON.</summary>
    public async Task<GooglePublicationReadiness> AssessPublicationAsync(Guid workspaceId, Guid questionnaireId,
        GooglePublicationOptions options, CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var questionnaire = await LoadQuestionnaireGraphAsync(db, workspaceId, actor, questionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The questionnaire is unavailable in this researcher workspace.");
        var archived = await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Status == WorkspaceStatus.Archived)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        var status = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        var readiness = GooglePublicationCompiler.Assess(workspaceId,
            QuestionnaireWorkbenchService.MapDetail(questionnaire, archived), QuestionnaireWorkbenchService.ReadDesign(questionnaire),
            options, status.ConnectedEmail ?? "", questionnaire.Questions.Where(q => q.IsUnsupportedExternalType).Select(q => q.Id).ToHashSet());
        var findings = readiness.Findings.ToList();
        if (await db.GoogleQuestionnairePublications.AsNoTracking().AnyAsync(p => p.ResearcherId == actor && p.WorkspaceId == workspaceId
            && p.QuestionnaireId == questionnaireId && (p.PublicationState == GooglePublicationState.Preparing
                || p.PublicationState == GooglePublicationState.ResourceCreated || p.PublicationState == GooglePublicationState.Verifying
                || p.PublicationState == GooglePublicationState.ReconciliationRequired), cancellationToken).ConfigureAwait(false))
            findings.Add(new("OutstandingPublication", GoogleCompatibilitySeverity.Blocking,
                "An earlier publication is still running or has an uncertain external outcome. Load its history and reconcile it before creating another form."));
        CheckCollectionActor(actor);
        if (archived) findings.Add(new("ArchivedWorkspace", GoogleCompatibilitySeverity.Blocking, "Archived workspaces are read-only."));
        if (directGoogleOptions?.IsConfigured != true)
            findings.Add(new("DesktopOAuthRequired", GoogleCompatibilitySeverity.Blocking,
                "Publishing requires the configured desktop Google OAuth client. An optional platform connection is not a Google publishing credential."));
        if (!status.IsConnected || !status.GrantedScopes.Contains(GoogleOAuthScopes.DriveFile, StringComparer.Ordinal))
            findings.Add(new("PublicationPermission", GoogleCompatibilitySeverity.Blocking,
                "Reconnect Google and explicitly approve access to app-created files before publishing."));
        return readiness with { Findings = findings };
    }

    public async Task<IReadOnlyList<GooglePublicationDto>> ListPublicationsAsync(Guid workspaceId, Guid questionnaireId,
        CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.ResearchQuestionnaires.AnyAsync(q => q.Id == questionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == actor, cancellationToken).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The questionnaire is unavailable in this researcher workspace.");
        var rows = await db.GoogleQuestionnairePublications.AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId && p.QuestionnaireId == questionnaireId && p.ResearcherId == actor)
            .OrderByDescending(p => p.CreatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        return rows.Select(MapPublication).ToArray();
    }

    public async Task<IReadOnlyList<GooglePublicationHistoryDto>> GetCollectionHistoryAsync(Guid workspaceId, Guid questionnaireId,
        CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.ResearchQuestionnaires.AnyAsync(q => q.Id == questionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == actor, cancellationToken).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The questionnaire is unavailable in this researcher workspace.");
        var rows = await db.GoogleCollectionOperations.AsNoTracking()
            .Where(p => p.WorkspaceId == workspaceId && p.QuestionnaireId == questionnaireId && p.ResearcherId == actor)
            .OrderByDescending(p => p.CreatedUtc).Select(p => new GooglePublicationHistoryDto(p.Id, p.Kind, p.State, p.Stage, p.CreatedUtc, p.UpdatedUtc, p.SafeError))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        return rows;
    }

    private async Task<Guid> AuthorizeCollectionOwnerAsync(Guid workspaceId, CancellationToken ct)
    {
        var actor = currentUser.ResearcherId;
        if (!actor.HasValue || !currentUser.IsAuthenticated || currentUser.IsLocked)
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, ct).ConfigureAwait(false);
        CheckCollectionActor(actor.Value);
        return actor.Value;
    }

    private void CheckCollectionActor(Guid actor)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != actor)
            throw new UnauthorizedAccessException("The active researcher changed. Reopen this operation in the intended researcher profile.");
    }

    private static GooglePublicationDto MapPublication(GoogleQuestionnairePublication p) => new(p.Id, p.QuestionnaireId,
        p.PublishedLocalRevision, p.ExternalFormId, p.ResponderUri, p.EditorUri, p.DestinationAccount, p.IsSimulated,
        p.PublicationState, p.CollectionState, p.SynchronizationState, p.SpreadsheetMode, p.SpreadsheetId,
        p.PublishedUtc, p.LastSuccessfulSyncUtc, p.Version)
    { Reconciliation = p.LastReconciliationJson is null ? null : System.Text.Json.JsonSerializer.Deserialize<GoogleResponseReconciliation>(p.LastReconciliationJson, CollectionJson) };
}
