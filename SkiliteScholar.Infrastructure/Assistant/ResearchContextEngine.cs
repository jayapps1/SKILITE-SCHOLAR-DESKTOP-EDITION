using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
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
public sealed partial class ResearchContextEngine(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IResearchStarterContextService starterContextService,
    IResearchTemplateContextService templateContextService,
    ISemanticRetrievalService retrievalService,
    IRagPreparationService ragPrepService,
    IAiProviderConfigurationService aiConfigService,
    IContextBudgetService budgetService,
    TimeProvider timeProvider,
    IAiModelRoutingService? routingService = null,
    IAiProviderProfileService? profileService = null,
    IQuestionnaireWorkbenchService? questionnaireService = null,
    IResearchIntelligenceService? intelligenceService = null,
    IResearchAlignmentService? alignmentService = null,
    IResearchEvidenceLifecycleService? evidenceLifecycle = null,
    IQuestionnaireWorkflowService? questionnaireWorkflow = null) : IResearchContextEngine
{
    public async Task<AssembledResearchContext> BuildContextAsync(
        BuildResearchContextRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxInputTokenBudget <= 0)
            throw new ArgumentOutOfRangeException(nameof(request), "The input budget must be positive.");
        // Local preview callers may intentionally request an undersized budget to inspect exclusions.
        // Avoid external retrieval for that case; actual generation rejects the final oversized prompt.
        var requestTextFitsBudget = (long)budgetService.EstimateTokens(request.UserPrompt)
            + budgetService.EstimateTokens(request.SelectedTextExcerpt) <= request.MaxInputTokenBudget;
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        var researcherId = currentUser.ResearcherId.Value;
        var sessionId = currentUser.ActiveSessionId;
        await workspaceService.EnsureAuthorizedOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var wsDto = await workspaceService.GetByIdAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Workspace not found or unauthorized.");

        var (configuredProvider, configuredModelId, hasProviderReady, activeProviderName, activeProviderModeLabel, providerReadinessMessage, activeProfileId) =
            await ResolveGenerationReadinessAsync(request, cancellationToken).ConfigureAwait(false);
        var missingWarnings = new List<string>();
        var excludedNotes = new List<string>();
        if (!requestTextFitsBudget) excludedNotes.Add("The request and selected text exceed the input budget. Academic retrieval was skipped; narrow the selection before generation.");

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

        if (request.IncludeAcademicRetrieval && requestTextFitsBudget && !string.IsNullOrWhiteSpace(retrievalQuery))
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
            if (request.ExcludedProjectEvidenceIds is { Count: > 0 } excludedIds)
                eligibleEvidence = eligibleEvidence.Where(e => !excludedIds.Contains(e.EvidenceId)).ToList();
            if (request.SelectedProjectEvidenceIds is { Count: > 0 })
            {
                var set = request.SelectedProjectEvidenceIds.ToHashSet();
                projectEvidence = eligibleEvidence.Where(e => set.Contains(e.EvidenceId)).ToList();
            }
            else
            {
                projectEvidence = eligibleEvidence.Where(e => !e.IsVisualEvidence ||
                    request.WriterDocumentSectionId.HasValue && e.AssociatedDocumentSectionIds?.Contains(request.WriterDocumentSectionId.Value) == true)
                    .OrderByDescending(e => e.IsVisualEvidence).Take(4).ToList();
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
                            ctx.ResearchConversations.Any(c => c.Id == m.ConversationId && c.WorkspaceId == request.WorkspaceId && c.ResearcherId == researcherId))
                .OrderByDescending(m => m.CreatedUtc)
                .Take(8)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            recent.Reverse();
            history.AddRange(recent.Select(m => new ConversationHistoryTurn(m.Role, m.Content)));
        }

        // 6. Relevance-rank and budget custom project fields without silent exclusions.
        var customFieldTokens = 0;
        var customFieldsTrimmed = false;
        if (starterSnapshot is not null && starterSnapshot.IncludedCustomFields.Count > 0)
        {
            var (keptCustomFields, cfTokens, cfTrimmed, cfExcluded) = SelectAndBudgetCustomFields(
                starterSnapshot.IncludedCustomFields,
                request.SelectedSectionId,
                request.UserPrompt,
                sectionSnapshot,
                request.MaxInputTokenBudget,
                budgetService);

            customFieldTokens = cfTokens;
            customFieldsTrimmed = cfTrimmed;
            excludedNotes.AddRange(cfExcluded);

            // Create an updated immutable copy for this request without mutating the cached snapshot.
            starterSnapshot = starterSnapshot with { IncludedCustomFields = keptCustomFields };
        }

        var alignmentContext = request.IncludeResearchStarter && alignmentService is not null
            ? await alignmentService.ApprovedWriterContextAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false) : null;
        if (request.IncludeResearchStarter && request.IncludeApprovedQuestionnaireFindings && evidenceLifecycle is not null)
        {
            var supportContext = await evidenceLifecycle.ApprovedWriterContextAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(supportContext)) alignmentContext = string.Join("\n", new[] { alignmentContext, supportContext }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        if (!string.IsNullOrEmpty(alignmentContext) && budgetService.EstimateTokens(alignmentContext) > Math.Max(100, request.MaxInputTokenBudget / 5))
        {
            // Omit the whole supplemental plan rather than truncating a limitation or implying a partial plan is complete.
            excludedNotes.Add("Approved alignment plans omitted because they exceed this request's planning-context budget.");
            alignmentContext = null;
        }
        var relatedWriting = request.IncludeRelatedWriting
            ? await LoadRelatedWritingAsync(request, excludedNotes, cancellationToken).ConfigureAwait(false) : [];
        if (!request.IncludeRelatedWriting) excludedNotes.Add("Related manuscript context excluded by user.");
        // 7. Apply deterministic token budget (reserving core prompt + starter + custom fields + section guidance).
        var coreTokens = 950 + budgetService.EstimateTokens(SkiliteScholar.Application.Writer.AcademicWritingPolicy.Directive)
            + budgetService.EstimateTokens(request.UserPrompt)
            + (starterSnapshot is not null ? budgetService.EstimateTokens(starterSnapshot.ProjectDescription) + 250 + customFieldTokens : 0)
            + (sectionSnapshot is not null ? 250 : 0)
            + budgetService.EstimateTokens(alignmentContext)
            + budgetService.EstimateTokens(request.SelectedTextExcerpt)
            + relatedWriting.Sum(s => budgetService.EstimateTokens(s.Excerpt) + 30);

        // 8. PII-free questionnaire, dataset & saved deterministic statistical findings (never raw respondent rows or PII).
        IReadOnlyList<QuestionnaireContextSummaryDto> questionnaireSummaries = [];
        if (questionnaireService is not null)
        {
            questionnaireSummaries = await questionnaireService.BuildContextSummariesAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<StatisticalFindingContextSummaryDto> statisticalSummaries = [];
        if (intelligenceService is not null)
        {
            statisticalSummaries = await intelligenceService.BuildStatisticalContextSummariesAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
            var staleCount = statisticalSummaries.Count(s => s.IsPotentiallyStale);
            if (staleCount > 0)
            {
                missingWarnings.Add($"{staleCount} saved statistical analysis run(s) may be outdated because the source dataset was updated.");
            }
            if (statisticalSummaries.Any(s => s.IsSimulated))
                excludedNotes.Add("Simulated findings remain labelled local summaries; their values are excluded from AI writing prompts and Writer empirical readiness.");
            // Retain explicitly labelled simulation summaries for existing local review/export callers.
            // Both provider prompt formatters exclude their values; Writer readiness also rejects them.
            statisticalSummaries = statisticalSummaries.Where(s => !s.IsPotentiallyStale
                && s.Status == SkiliteScholar.Domain.Analysis.AnalysisFindingStatus.ApprovedFinding).ToArray();
        }

        if (!request.IncludeApprovedQuestionnaireFindings)
        {
            questionnaireSummaries = []; statisticalSummaries = [];
            missingWarnings.Add("Questionnaire findings were deliberately excluded for this writing operation. Do not invent unavailable empirical results, tables, significance or objective-achievement claims.");
        }
        else if (questionnaireWorkflow is not null && request.WriterDocumentSectionId is { } writerSection)
        {
            var readiness = await questionnaireWorkflow.GetEvidenceReadinessAsync(request.WorkspaceId, writerSection, cancellationToken).ConfigureAwait(false);
            statisticalSummaries = statisticalSummaries.Where(s => readiness.ApprovedRunIds.Contains(s.RunId) && !s.IsSimulated).ToArray();
            if (readiness.RequiresEvidence && readiness.State != QuestionnaireEvidenceReadinessState.ApprovedCurrent) missingWarnings.Add(readiness.Message);
        }

        // Reserve complete approved findings before the existing evidence budget allocator runs.
        // Never truncate a table halfway or silently change a denominator to fit a prompt.
        var supplementalTokens = 0; var remaining = Math.Max(0, request.MaxInputTokenBudget - coreTokens - 200);
        var boundedFindings = new List<StatisticalFindingContextSummaryDto>();
        foreach (var finding in statisticalSummaries)
        {
            var cost = budgetService.EstimateTokens(JsonSerializer.Serialize(finding)) + 60;
            if (cost > remaining) continue;
            boundedFindings.Add(finding); supplementalTokens += cost; remaining -= cost;
        }
        var boundedQuestionnaires = new List<QuestionnaireContextSummaryDto>();
        foreach (var instrument in questionnaireSummaries)
        {
            var cost = budgetService.EstimateTokens(JsonSerializer.Serialize(instrument)) + 40;
            if (cost > remaining) continue;
            boundedQuestionnaires.Add(instrument); supplementalTokens += cost; remaining -= cost;
        }
        var supplementalTrimmed = boundedFindings.Count != statisticalSummaries.Count || boundedQuestionnaires.Count != questionnaireSummaries.Count;
        if (supplementalTrimmed)
        {
            excludedNotes.Add($"Prompt budget omitted {statisticalSummaries.Count - boundedFindings.Count} complete approved finding(s) and {questionnaireSummaries.Count - boundedQuestionnaires.Count} instrument metadata block(s). Complete results remain saved for review/export.");
            missingWarnings.Add("Some saved evidence was omitted for the input budget. Do not infer values or conclusions from omitted tables.");
        }
        statisticalSummaries = boundedFindings; questionnaireSummaries = boundedQuestionnaires;
        var (keptAcademic, keptProject, keptHistory, estTokens, wasTrimmed, budgetExcluded) = budgetService.ApplyBudget(
            request.MaxInputTokenBudget, coreTokens + supplementalTokens, academicEvidence, projectEvidence, history);
        wasTrimmed |= customFieldsTrimmed || supplementalTrimmed;
        excludedNotes.AddRange(budgetExcluded);

        // Context retrieval crosses several asynchronous services. Never release an earlier
        // researcher's context after a lock, sign-out, account switch or replacement session.
        cancellationToken.ThrowIfCancellationRequested();
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != researcherId
            || currentUser.ActiveSessionId != sessionId)
            throw new UnauthorizedAccessException("The researcher session changed while research context was loading. Unlock the current profile and retry.");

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
            ConfiguredProvider: configuredProvider,
            ConfiguredModelId: configuredModelId,
            HasApiKeyConfigured: hasProviderReady,
            RetrievalModeExecuted: executedMode,
            UsedKeywordFallback: usedKeywordFallback,
            RetrievalNotice: retrievalNotice,
            AssembledUtc: timeProvider.GetUtcNow().UtcDateTime,
            ActiveProviderDisplayName: activeProviderName,
            ActiveProviderModeLabel: activeProviderModeLabel,
            ProviderReadinessMessage: providerReadinessMessage,
            ActiveProviderProfileId: activeProfileId,
            DocumentType: wsDto.DocumentType,
            QuestionnaireContextSummaries: questionnaireSummaries,
            StatisticalFindingSummaries: statisticalSummaries,
            ApprovedAlignmentContext: alignmentContext,
            RelatedWriting: relatedWriting,
            SelectedTextExcerpt: request.SelectedTextExcerpt);
    }

    private async Task<(AiProviderKind Kind, string ModelId, bool IsReady, string ProviderName, string ModeLabel, string? ReadinessMessage, Guid? ProfileId)>
        ResolveGenerationReadinessAsync(BuildResearchContextRequest request, CancellationToken cancellationToken)
    {
        if (profileService is not null && request.ProviderProfileIdOverride.HasValue)
        {
            var explicitProfile = await profileService.GetByIdAsync(request.ProviderProfileIdOverride.Value, cancellationToken).ConfigureAwait(false);
            if (explicitProfile is null)
            {
                return (AiProviderKind.OpenAi, string.Empty, false, "Unavailable Provider", "Not Configured",
                    "The selected AI provider connection could not be found for your account. Choose a valid provider in AI Providers.", null);
            }

            return EvaluateDynamicProfileReadiness(explicitProfile, request.ModelIdOverride);
        }

        if (routingService is not null && profileService is not null)
        {
            var taskRole = request.Mode switch
            {
                ResearchContextMode.ProjectDocumentation => AiTaskRole.TechnicalDocumentation,
                ResearchContextMode.AcademicWritingImprovement => AiTaskRole.WritingImprovement,
                ResearchContextMode.AiDraftPreparation => AiTaskRole.AiDraftGeneration,
                _ when request.RequestType == ResearchRequestType.MethodologyAssistance => AiTaskRole.ResearchMethodology,
                _ when request.RequestType is ResearchRequestType.SourceSummarization or ResearchRequestType.LiteratureComparison or ResearchRequestType.ResearchGapExploration => AiTaskRole.LiteratureReview,
                _ when request.RequestType == ResearchRequestType.TechnicalExplanation => AiTaskRole.TechnicalDocumentation,
                _ => AiTaskRole.ResearchAssistant
            };

            var route = await routingService.ResolveRouteAsync(taskRole, request.WorkspaceId, cancellationToken).ConfigureAwait(false);
            if (route is not null)
            {
                return EvaluateDynamicProfileReadiness(route.Value.Profile, request.ModelIdOverride ?? route.Value.ModelId);
            }

            var profiles = await profileService.ListForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
            if (profiles.Count > 0)
            {
                return (AiProviderKind.OpenAi, string.Empty, false, "No Default Provider", "Not Configured",
                    "No enabled default generation AI provider is selected. Open AI Providers and choose a default generation provider.", null);
            }
        }

        // Legacy fallback when no dynamic provider profiles exist yet.
        var activeKind = await aiConfigService.GetActiveProviderKindAsync(cancellationToken).ConfigureAwait(false);
        var aiCfg = await aiConfigService.GetForCurrentResearcherAsync(activeKind, cancellationToken).ConfigureAwait(false);
        var legacyMode = activeKind == AiProviderKind.SkiliteCloud ? "Skilite Cloud AI"
            : activeKind == AiProviderKind.Ollama ? "Local AI"
            : "Personal API";
        var legacyReadyMsg = aiCfg.HasApiKeyConfigured
            ? null
            : $"No API key or connection is configured for {activeKind}. Open AI Providers to configure a personal, local, or Skilite Cloud provider.";
        return (aiCfg.ProviderKind, request.ModelIdOverride ?? aiCfg.GenerationModelId, aiCfg.HasApiKeyConfigured, activeKind.ToString(), legacyMode, legacyReadyMsg, null);
    }

    private static (AiProviderKind Kind, string ModelId, bool IsReady, string ProviderName, string ModeLabel, string? ReadinessMessage, Guid? ProfileId)
        EvaluateDynamicProfileReadiness(AiProviderProfileDto profile, string? modelOverride)
    {
        var kind = profile.AdapterKind switch
        {
            AiAdapterKind.GeminiNative => AiProviderKind.GoogleGemini,
            AiAdapterKind.AnthropicNative => AiProviderKind.AnthropicClaude,
            AiAdapterKind.OllamaLocal => AiProviderKind.Ollama,
            AiAdapterKind.SkiliteCloudManaged => AiProviderKind.SkiliteCloud,
            _ => AiProviderKind.OpenAi
        };

        var modeLabel = profile.AdapterKind switch
        {
            AiAdapterKind.OllamaLocal => "Local AI",
            AiAdapterKind.SkiliteCloudManaged => "Skilite Cloud AI",
            _ => "Personal API"
        };

        var modelId = !string.IsNullOrWhiteSpace(modelOverride)
            ? modelOverride.Trim()
            : AiModelRecommendationPolicy.SelectRecommendedGenerationModel(
                profile.AdapterKind, profile.ProviderPresetId, profile.Models)?.ModelId
              ?? string.Empty;

        if (!profile.IsEnabled)
        {
            return (kind, modelId, false, profile.ConnectionName, modeLabel,
                $"AI provider \"{profile.ConnectionName}\" is disabled. Enable it in AI Providers or choose another provider.", profile.Id);
        }

        if (string.IsNullOrWhiteSpace(modelId))
        {
            return (kind, string.Empty, false, profile.ConnectionName, modeLabel,
                $"No generation model is configured for \"{profile.ConnectionName}\". Add or discover a model in AI Providers.", profile.Id);
        }

        var isReady = profile.AdapterKind == AiAdapterKind.OllamaLocal || profile.HasCredentialConfigured;
        var msg = isReady
            ? null
            : profile.AdapterKind == AiAdapterKind.SkiliteCloudManaged
                ? "Skilite Cloud AI requires a linked Skilite Cloud account with an active Companion or Platinum plan. Link your account in Plans & Billing or switch to a personal AI provider."
                : $"No API key is saved for \"{profile.ConnectionName}\" ({profile.ProviderDisplayName}). Open AI Providers to add your key.";

        return (kind, modelId, isReady, profile.ConnectionName, modeLabel, msg, profile.Id);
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

    private static (
        IReadOnlyList<ContextCustomFieldEntry> KeptFields,
        int UsedTokens,
        bool WasTrimmed,
        IReadOnlyList<string> ExcludedNotes)
        SelectAndBudgetCustomFields(
            IReadOnlyList<ContextCustomFieldEntry> fields,
            Guid? selectedSectionId,
            string userPrompt,
            TemplateSectionContextSnapshot? section,
            int maxInputTokenBudget,
            IContextBudgetService budgetService)
    {
        var excluded = new List<string>();
        var candidates = new List<(ContextCustomFieldEntry Field, int OriginalIndex, int RelevanceScore)>();

        var queryText = string.Join(' ', new[]
        {
            userPrompt,
            section?.VisibleTitle,
            section?.Guidance.Purpose,
            section?.Guidance.RequiredTopics
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        var queryTerms = TokenizeForRelevance(queryText);

        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            if (field.TargetTemplateSectionId.HasValue &&
                (!selectedSectionId.HasValue || field.TargetTemplateSectionId != selectedSectionId))
            {
                excluded.Add($"Excluded subsection-scoped custom project field \"{field.Name}\" because a different template section is active.");
                continue;
            }

            if (field.IsMissing || string.IsNullOrWhiteSpace(field.Value))
            {
                excluded.Add($"Excluded custom project field \"{field.Name}\" because it has no description.");
                continue;
            }

            var score = field.TargetTemplateSectionId.HasValue && selectedSectionId.HasValue && field.TargetTemplateSectionId == selectedSectionId
                ? 10
                : 0;

            if (queryTerms.Count > 0)
            {
                var nameTerms = TokenizeForRelevance(field.Name);
                var valueTerms = TokenizeForRelevance(field.Value);
                score += nameTerms.Count(queryTerms.Contains) * 3;
                score += valueTerms.Count(queryTerms.Contains);
            }

            candidates.Add((field, i, score));
        }

        // Order by relevance descending, preserving the researcher's display order on ties.
        var ordered = candidates
            .OrderByDescending(c => c.RelevanceScore)
            .ThenBy(c => c.OriginalIndex)
            .ToList();

        // Allocate up to 25% of the input token budget (minimum 250 tokens) to custom project fields.
        var customFieldBudget = Math.Max(250, (int)(Math.Max(1000, maxInputTokenBudget) * 0.25));
        var kept = new List<ContextCustomFieldEntry>();
        var usedTokens = 0;
        var trimmed = false;

        foreach (var item in ordered)
        {
            var cost = budgetService.EstimateTokens(item.Field.Name) + budgetService.EstimateTokens(item.Field.Value) + 8;
            if (usedTokens + cost <= customFieldBudget)
            {
                kept.Add(item.Field);
                usedTokens += cost;
            }
            else
            {
                trimmed = true;
                excluded.Add($"Excluded custom project field \"{item.Field.Name}\" due to context token budget.");
            }
        }

        return (kept, usedTokens, trimmed, excluded);
    }

    private static HashSet<string> TokenizeForRelevance(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        return text
            .Split([' ', '\t', '\r', '\n', ',', '.', ';', ':', '(', ')', '[', ']', '/', '\\', '-', '_', '"', '\'', '?', '!'],
                StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(t => t.Length >= 3)
            .ToHashSet(StringComparer.Ordinal);
    }
}
