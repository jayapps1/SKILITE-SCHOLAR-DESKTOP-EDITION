using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Assistant;

/// <summary>
/// Assembles an immutable, privacy-checked, token-budgeted <see cref="AssembledResearchContext"/>
/// combining Research Starter, Active Template section guidance, retrieved academic evidence,
/// explicitly selected project evidence, and recent conversation history.
/// </summary>
public sealed class ResearchContextEngine(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IResearchStarterContextService starterContextService,
    IResearchTemplateContextService templateContextService,
    ISemanticRetrievalService retrievalService,
    IRagPreparationService ragPrepService,
    IAiProviderConfigurationService aiConfigService,
    IContextBudgetService budgetService,
    TimeProvider timeProvider) : IResearchContextEngine
{
    public async Task<AssembledResearchContext> BuildContextAsync(
        BuildResearchContextRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var wsDto = await workspaceService.GetByIdAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Workspace not found or unauthorized.");

        var aiCfg = await aiConfigService.GetForCurrentResearcherAsync(AiProviderKind.OpenAi, cancellationToken).ConfigureAwait(false);
        var missingWarnings = new List<string>();
        var excludedNotes = new List<string>();

        // 1. Research Starter snapshot (PII-free, AI-eligible custom fields only).
        ResearchStarterContextSnapshot? starterSnapshot = null;
        if (request.IncludeResearchStarter)
        {
            starterSnapshot = await starterContextService.BuildSnapshotAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
            if (starterSnapshot is null)
            {
                missingWarnings.Add("Research Starter has not been started for this workspace; project context is limited.");
            }
            else if (starterSnapshot.MissingInformationWarnings.Count > 0)
            {
                missingWarnings.AddRange(starterSnapshot.MissingInformationWarnings.Take(3));
            }
        }
        else
        {
            excludedNotes.Add("Research Starter context excluded by user.");
        }

        // 2. Active Template section guidance (only from the workspace's active template).
        TemplateSectionContextSnapshot? sectionSnapshot = null;
        if (request.IncludeActiveTemplate && request.SelectedSectionId.HasValue)
        {
            sectionSnapshot = await templateContextService.BuildSectionContextAsync(
                request.WorkspaceId, request.SelectedSectionId.Value, cancellationToken).ConfigureAwait(false);
            if (sectionSnapshot is null)
            {
                missingWarnings.Add("Selected template section was not found in the active workspace template.");
            }
            else if (sectionSnapshot.MissingInformationWarnings.Count > 0)
            {
                missingWarnings.AddRange(sectionSnapshot.MissingInformationWarnings.Take(2));
            }
        }
        else if (request.Mode == ResearchContextMode.SectionAssistance && !request.SelectedSectionId.HasValue)
        {
            missingWarnings.Add("Section Assistance mode is active, but no template section is selected.");
        }

        // 3. Build focused retrieval query and retrieve academic evidence.
        var retrievalQuery = BuildFocusedRetrievalQuery(request.UserPrompt, starterSnapshot, sectionSnapshot);
        IReadOnlyList<EvidenceReferenceDto> academicEvidence = [];
        RetrievalMode? executedMode = null;
        var usedKeywordFallback = false;
        string? retrievalNotice = null;

        if (request.IncludeAcademicRetrieval && !string.IsNullOrWhiteSpace(retrievalQuery))
        {
            var retrievalResp = await retrievalService.RetrieveAsync(new RetrievalRequest(
                WorkspaceId: request.WorkspaceId,
                Query: retrievalQuery,
                Mode: request.RetrievalMode,
                TopK: Math.Clamp(request.TopK, 1, 15),
                SelectedSourceIds: request.SelectedSourceIds), cancellationToken).ConfigureAwait(false);

            academicEvidence = retrievalResp.Results;
            executedMode = retrievalResp.ExecutedMode;
            usedKeywordFallback = retrievalResp.UsedKeywordFallback;
            retrievalNotice = retrievalResp.Notice;

            if (academicEvidence.Count == 0 && request.Mode == ResearchContextMode.SourceGroundedResearch)
            {
                missingWarnings.Add("No supporting academic passages were retrieved from this workspace. The assistant will acknowledge the literature gap.");
            }
        }

        // 4. Explicitly selected AI-eligible project evidence (never includes local-only / secret-flagged files).
        IReadOnlyList<RagProjectEvidenceRecord> projectEvidence = [];
        if (request.IncludeProjectEvidence)
        {
            var eligibleEvidence = await ragPrepService.GetAiEligibleProjectEvidenceAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
            if (request.SelectedProjectEvidenceIds is { Count: > 0 })
            {
                var set = request.SelectedProjectEvidenceIds.ToHashSet();
                projectEvidence = eligibleEvidence.Where(e => set.Contains(e.EvidenceId)).ToList();
            }
            else
            {
                projectEvidence = eligibleEvidence.Take(4).ToList();
            }
        }

        // 5. Recent conversation history (scoped strictly to workspace + conversation).
        var history = new List<ConversationHistoryTurn>();
        if (request.ConversationId.HasValue)
        {
            await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var recent = await ctx.ResearchMessages
                .AsNoTracking()
                .Where(m => m.ConversationId == request.ConversationId.Value &&
                            ctx.ResearchConversations.Any(c => c.Id == m.ConversationId && c.WorkspaceId == request.WorkspaceId))
                .OrderByDescending(m => m.CreatedUtc)
                .Take(8)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            recent.Reverse();
            history.AddRange(recent.Select(m => new ConversationHistoryTurn(m.Role, m.Content)));
        }

        // 6. Apply deterministic token budget (reserving core prompt + starter + section guidance).
        var coreTokens = 450
            + budgetService.EstimateTokens(request.UserPrompt)
            + (starterSnapshot is not null ? budgetService.EstimateTokens(starterSnapshot.ProjectDescription) + 250 : 0)
            + (sectionSnapshot is not null ? 250 : 0);

        var (keptAcademic, keptProject, keptHistory, estTokens, wasTrimmed, budgetExcluded) = budgetService.ApplyBudget(
            request.MaxInputTokenBudget, coreTokens, academicEvidence, projectEvidence, history);

        excludedNotes.AddRange(budgetExcluded);

        return new AssembledResearchContext(
            WorkspaceId: request.WorkspaceId,
            WorkspaceTitle: wsDto.Title,
            Mode: request.Mode,
            RequestType: request.RequestType,
            UserPrompt: request.UserPrompt.Trim(),
            ConstructedRetrievalQuery: retrievalQuery,
            StarterContext: starterSnapshot,
            SectionContext: sectionSnapshot,
            RetrievedAcademicEvidence: keptAcademic,
            SelectedProjectEvidence: keptProject,
            RecentHistory: keptHistory,
            MissingInformationWarnings: missingWarnings.Distinct().ToList(),
            ExcludedContextNotes: excludedNotes,
            EstimatedInputTokens: estTokens,
            MaxInputTokenBudget: request.MaxInputTokenBudget,
            WasTrimmedForBudget: wasTrimmed,
            ConfiguredProvider: aiCfg.ProviderKind,
            ConfiguredModelId: aiCfg.GenerationModelId,
            HasApiKeyConfigured: aiCfg.HasApiKeyConfigured,
            RetrievalModeExecuted: executedMode,
            UsedKeywordFallback: usedKeywordFallback,
            RetrievalNotice: retrievalNotice,
            AssembledUtc: timeProvider.GetUtcNow().UtcDateTime);
    }

    private static string BuildFocusedRetrievalQuery(
        string userPrompt,
        ResearchStarterContextSnapshot? starter,
        TemplateSectionContextSnapshot? section)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(userPrompt)) parts.Add(userPrompt.Trim());
        if (section is not null && !string.IsNullOrWhiteSpace(section.VisibleTitle)) parts.Add(section.VisibleTitle);
        if (starter is not null && !string.IsNullOrWhiteSpace(starter.ProjectTitle) && parts.Sum(p => p.Length) < 160)
        {
            parts.Add(starter.ProjectTitle);
        }

        var combined = string.Join(" — ", parts);
        return combined.Length > 350 ? combined[..350] : combined;
    }
}
