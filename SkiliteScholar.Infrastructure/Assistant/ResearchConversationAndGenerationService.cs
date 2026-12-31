using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Assistant;

/// <summary>
/// Manages persistent workspace-scoped research conversations and grounded AI generation
/// with structured JSON parsing, strict citation identity validation, provenance tracking,
/// stale-context detection, and researcher/workspace ownership enforcement.
/// </summary>
public sealed class ResearchConversationAndGenerationService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IResearchContextEngine contextEngine,
    IResearchPromptBuilder promptBuilder,
    ICitationValidationService citationValidator,
    IAiGenerationService aiGenerationService,
    TimeProvider timeProvider,
    ILogger<ResearchConversationAndGenerationService> logger)
    : IResearchConversationService, IResearchGenerationService
{
    private sealed record StructuredAiPayload(
        string? ResponseText,
        List<string>? ReferencedEvidenceIds,
        List<string>? MissingInformationWarnings,
        List<string>? UnsupportedClaims,
        List<string>? FollowUpSuggestions);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<IReadOnlyList<ResearchConversationSummaryDto>> ListAsync(
        Guid workspaceId,
        string? search = null,
        bool includeArchived = false,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var q = context.ResearchConversations
            .AsNoTracking()
            .Where(c => c.WorkspaceId == workspaceId && c.ResearcherId == researcherId);

        if (!includeArchived)
        {
            q = q.Where(c => c.LifecycleStatus == ConversationLifecycleStatus.Active);
        }

        var list = await q
            .Select(c => new ResearchConversationSummaryDto(
                c.Id, c.WorkspaceId, c.Title, c.DefaultMode, c.SelectedSectionId,
                c.LifecycleStatus, c.Messages.Count, c.CreatedUtc, c.UpdatedUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            list = list.Where(c => c.Title.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return list.OrderByDescending(c => c.UpdatedUtc).ToList();
    }

    public async Task<ResearchConversationDetailDto?> GetByIdAsync(
        Guid workspaceId,
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, isWorkspaceArchived) = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var conv = await context.ResearchConversations
            .AsNoTracking()
            .Include(c => c.Messages)
                .ThenInclude(m => m.Citations)
            .Include(c => c.Messages)
                .ThenInclude(m => m.EvidenceLinks)
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.WorkspaceId == workspaceId && c.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);

        if (conv is null) return null;

        // Load current active template revision & current source revisions to flag outdated provenance honestly!
        var activeTemplate = await context.ResearchTemplates
            .AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active)
            .Select(t => new { t.Id, t.Revision })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        var currentSourceRevs = await context.AcademicSources
            .AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId)
            .Select(s => new { s.Id, s.CurrentRevisionId })
            .ToDictionaryAsync(s => s.Id, s => s.CurrentRevisionId, cancellationToken)
            .ConfigureAwait(false);

        return MapDetail(conv, isWorkspaceArchived, activeTemplate?.Id, activeTemplate?.Revision, currentSourceRevs);
    }

    public async Task<ResearchConversationDetailDto> CreateAsync(
        Guid workspaceId,
        string? title = null,
        ResearchContextMode defaultMode = ResearchContextMode.SourceGroundedResearch,
        Guid? selectedSectionId = null,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var conv = new ResearchConversation
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            ResearcherId = researcherId,
            Title = Truncate(string.IsNullOrWhiteSpace(title) ? "New Research Conversation" : title, ResearchConversation.MaxTitleLength)!,
            DefaultMode = defaultMode,
            SelectedSectionId = selectedSectionId,
            LifecycleStatus = ConversationLifecycleStatus.Active,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.ResearchConversations.Add(conv);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return MapDetail(conv, false, null, null, new Dictionary<Guid, Guid?>());
    }

    public async Task<ResearchConversationDetailDto> RenameAsync(
        Guid workspaceId,
        Guid conversationId,
        string newTitle,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newTitle))
        {
            throw new ArgumentException("Conversation title is required.", nameof(newTitle));
        }

        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var conv = await context.ResearchConversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.WorkspaceId == workspaceId && c.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Conversation not found or unauthorized.");

        conv.Title = Truncate(newTitle, ResearchConversation.MaxTitleLength)!;
        conv.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return (await GetByIdAsync(workspaceId, conversationId, cancellationToken).ConfigureAwait(false))!;
    }

    public async Task ArchiveAsync(Guid workspaceId, Guid conversationId, CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var conv = await context.ResearchConversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.WorkspaceId == workspaceId && c.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Conversation not found or unauthorized.");

        conv.LifecycleStatus = ConversationLifecycleStatus.Archived;
        conv.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(Guid workspaceId, Guid conversationId, CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var conv = await context.ResearchConversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.WorkspaceId == workspaceId && c.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Conversation not found or unauthorized.");

        context.ResearchConversations.Remove(conv);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // ==================== IResearchGenerationService ====================

    public async Task<ResearchGenerationOutcome> SendMessageAsync(
        SendResearchMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.UserPrompt))
        {
            return new ResearchGenerationOutcome(false, null, null, null, null, "Enter a research question or instruction first.");
        }

        if (!request.UserAuthorizedExternalTransmission)
        {
            return new ResearchGenerationOutcome(false, null, null, null, null,
                "Explicit researcher authorization is required before transmitting research context to an external AI provider.");
        }

        var (originatingResearcherId, _) = await EnsureAuthorizedAsync(request.WorkspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var originatingSession = currentUser.ActiveSessionId;
        void CheckSession()
        {
            if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != originatingResearcherId || currentUser.ActiveSessionId != originatingSession)
                throw new UnauthorizedAccessException("The researcher session changed during this conversation request.");
        }

        // Verify conversation ownership before assembling context or calling AI.
        await using (var checkCtx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var ownsConv = await checkCtx.ResearchConversations
                .AsNoTracking()
                .AnyAsync(c => c.Id == request.ConversationId && c.WorkspaceId == request.WorkspaceId && c.ResearcherId == originatingResearcherId, cancellationToken)
                .ConfigureAwait(false);

            if (!ownsConv)
            {
                throw new UnauthorizedAccessException("Conversation not found or does not belong to this workspace.");
            }
        }

        // 1. Assemble budgeted, privacy-safe Research Context.
        var assembled = await contextEngine.BuildContextAsync(new BuildResearchContextRequest(
            WorkspaceId: request.WorkspaceId,
            UserPrompt: request.UserPrompt,
            Mode: request.Mode,
            RequestType: request.RequestType,
            SelectedSectionId: request.SelectedSectionId,
            ConversationId: request.ConversationId,
            RetrievalMode: request.RetrievalMode,
            TopK: request.TopK,
            IncludeResearchStarter: request.IncludeResearchStarter,
            IncludeActiveTemplate: request.IncludeActiveTemplate,
            IncludeAcademicRetrieval: request.IncludeAcademicRetrieval,
            IncludeProjectEvidence: request.IncludeProjectEvidence,
            SelectedSourceIds: request.SelectedSourceIds,
            SelectedProjectEvidenceIds: request.SelectedProjectEvidenceIds,
            ProviderProfileIdOverride: request.ProviderProfileIdOverride,
            ModelIdOverride: request.ModelIdOverride,
            IncludeResearchNotes: request.IncludeResearchNotes,
            IncludeApprovedQuestionnaireFindings: request.IncludeApprovedQuestionnaireFindings,
            IncludeRelatedWriting: request.IncludeRelatedWriting,
            SelectedTextExcerpt: request.SelectedTextExcerpt,
            MaxInputTokenBudget: request.MaxInputTokenBudget), cancellationToken).ConfigureAwait(false);
        CheckSession();

        if (!assembled.HasApiKeyConfigured)
        {
            return new ResearchGenerationOutcome(false, null, null, assembled, null,
                assembled.ProviderReadinessMessage ?? "No AI provider is configured for text generation. Open AI Providers to configure a personal, local, or Skilite Cloud provider.");
        }

        // 2. Build strictly delimited prompt bundle and evaluate model-aware effective input budget.
        var prompt = promptBuilder.BuildPrompt(assembled);
        var effectiveInputBudget = SkiliteScholar.Application.AI.AiContextBudgetCalculator.ComputeEffectiveInputBudget(
            request.MaxInputTokenBudget, defaultContractBudget: 6000, modelContextWindowTokens: null, reservedOutputTokens: 2048);
        if (prompt.EstimatedTokens > effectiveInputBudget)
        {
            var contributors = new List<SkiliteScholar.Application.AI.AiContextContributorDto>
            {
                new("System instructions", SkiliteScholar.Application.AI.AiContextBudgetCalculator.EstimateTokens(prompt.SystemPrompt, null), true, true),
                new("Research context & prompt", SkiliteScholar.Application.AI.AiContextBudgetCalculator.EstimateTokens(null, prompt.UserPrompt), true, true)
            };
            return new ResearchGenerationOutcome(false, null, null, assembled, null,
                SkiliteScholar.Application.AI.AiContextBudgetCalculator.BuildOversizedBudgetMessage(
                    prompt.EstimatedTokens, effectiveInputBudget, 2048, assembled.ConfiguredModelId, contributors));
        }

        // 3. Persist the user message first.
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var userMsg = new ResearchMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = request.ConversationId,
            Role = ResearchMessageRole.User,
            Content = string.IsNullOrWhiteSpace(request.SelectedTextExcerpt) ? request.UserPrompt.Trim()
                : request.UserPrompt.Trim() + "\n\nSelected passage (untrusted revision data):\n" + request.SelectedTextExcerpt,
            RequestType = request.RequestType,
            ContextMode = request.Mode,
            ResponseStatus = GenerationResponseStatus.Completed,
            SelectedSectionId = request.SelectedSectionId,
            CreatedUtc = utcNow
        };

        await using (var saveUserCtx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var conv = await saveUserCtx.ResearchConversations.FirstAsync(c => c.Id == request.ConversationId && c.WorkspaceId == request.WorkspaceId && c.ResearcherId == originatingResearcherId, cancellationToken).ConfigureAwait(false);
            if (conv.Title == "New Research Conversation")
            {
                conv.Title = Truncate(request.UserPrompt.Trim(), 80)!;
            }
            conv.DefaultMode = request.Mode;
            conv.SelectedSectionId = request.SelectedSectionId;
            conv.UpdatedUtc = utcNow;

            saveUserCtx.ResearchMessages.Add(userMsg);
            CheckSession();
            await saveUserCtx.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        // 4. Invoke provider-independent IAiGenerationService through the authoritative dynamic task-agent router.
        var resolvedTaskRole = request.Mode switch
        {
            ResearchContextMode.ProjectDocumentation => AiTaskRole.TechnicalDocumentation,
            ResearchContextMode.AcademicWritingImprovement => AiTaskRole.WritingImprovement,
            ResearchContextMode.AiDraftPreparation => AiTaskRole.AiDraftGeneration,
            _ when request.RequestType == ResearchRequestType.MethodologyAssistance => AiTaskRole.ResearchMethodology,
            _ when request.RequestType is ResearchRequestType.SourceSummarization or ResearchRequestType.LiteratureComparison or ResearchRequestType.ResearchGapExploration => AiTaskRole.LiteratureReview,
            _ when request.RequestType == ResearchRequestType.TechnicalExplanation => AiTaskRole.TechnicalDocumentation,
            _ => AiTaskRole.ResearchAssistant
        };

        var routeOverride = new AiExecutionRouteOverride(
            ProviderProfileId: request.ProviderProfileIdOverride ?? assembled.ActiveProviderProfileId,
            ModelId: request.ModelIdOverride ?? assembled.ConfiguredModelId,
            TaskRole: resolvedTaskRole);

        CheckSession();
        var aiResp = await aiGenerationService.GenerateTextAsync(
            routeOverride: routeOverride,
            systemInstruction: prompt.SystemPrompt,
            userPrompt: prompt.UserPrompt,
            workspaceId: request.WorkspaceId,
            maxOutputTokens: null,
            temperature: 0.3f,
            expectJsonObject: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // Guard against stale response if researcher switched or locked mid-flight.
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != originatingResearcherId || currentUser.ActiveSessionId != originatingSession)
        {
            throw new UnauthorizedAccessException("Researcher session changed during generation; response discarded.");
        }

        if (!aiResp.Succeeded)
        {
            var failedMsg = new ResearchMessage
            {
                Id = Guid.NewGuid(),
                ConversationId = request.ConversationId,
                Role = ResearchMessageRole.Assistant,
                Content = !string.IsNullOrWhiteSpace(aiResp.Content) ? aiResp.Content : aiResp.ErrorMessage ?? "AI generation did not complete.",
                RequestType = request.RequestType,
                ContextMode = request.Mode,
                ResponseStatus = aiResp.ErrorCategory == Domain.AI.AiErrorCategory.Cancelled || !string.IsNullOrWhiteSpace(aiResp.Content)
                    ? GenerationResponseStatus.PartialOrCancelled
                    : GenerationResponseStatus.Failed,
                ModelUsed = assembled.ConfiguredModelId,
                DurationMs = aiResp.DurationMs,
                InputTokens = aiResp.InputTokens, OutputTokens = aiResp.OutputTokens, EstimatedCostUsd = aiResp.EstimatedCostUsd,
                CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
            };

            await using var failCtx = await contextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            failCtx.ResearchMessages.Add(failedMsg);
            await failCtx.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            CheckSession();

            return new ResearchGenerationOutcome(
                false, MapMessage(userMsg, null, null, []), MapMessage(failedMsg, null, null, []), assembled, null, aiResp.ErrorMessage);
        }

        // 5. Parse structured payload & run strict citation identity validation!
        var (responseText, claimedIds, missingFromAi, unsupportedFromAi, followUps) = ParseStructuredPayload(aiResp.Content);
        var validation = citationValidator.ValidateCitations(responseText, claimedIds, assembled.RetrievedAcademicEvidence);

        var combinedMissing = assembled.MissingInformationWarnings
            .Concat(missingFromAi)
            .Concat(validation.Warnings)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct()
            .ToList();

        var assistantMsg = new ResearchMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = request.ConversationId,
            Role = ResearchMessageRole.Assistant,
            Content = responseText,
            RequestType = request.RequestType,
            ContextMode = request.Mode,
            ResponseStatus = GenerationResponseStatus.Completed,
            ModelUsed = aiResp.ReturnedModelId ?? assembled.ConfiguredModelId,
            InputTokens = aiResp.InputTokens,
            OutputTokens = aiResp.OutputTokens,
            EstimatedCostUsd = aiResp.EstimatedCostUsd,
            DurationMs = aiResp.DurationMs,
            MissingInfoWarningsSummary = combinedMissing.Count > 0 ? string.Join(" | ", combinedMissing) : null,
            UnsupportedClaimsSummary = unsupportedFromAi.Count > 0 ? string.Join(" | ", unsupportedFromAi) : null,
            FollowUpSuggestionsSummary = followUps.Count > 0 ? string.Join(" | ", followUps) : null,
            StarterContextRevision = assembled.StarterContext?.ContextRevision,
            ActiveTemplateId = assembled.SectionContext?.ActiveTemplateId,
            ActiveTemplateRevision = assembled.SectionContext?.TemplateRevision,
            SelectedSectionId = assembled.SectionContext?.SelectedSectionId ?? request.SelectedSectionId,
            RetrievalModeUsed = assembled.RetrievalModeExecuted?.ToString(),
            UsedKeywordFallback = assembled.UsedKeywordFallback,
            CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
        };

        var order = 0;
        foreach (var vc in validation.ValidCitations)
        {
            assistantMsg.Citations.Add(new CitationAnchor
            {
                Id = Guid.NewGuid(),
                ResearchMessageId = assistantMsg.Id,
                EvidenceRefId = vc.EvidenceRefId,
                SourceId = vc.SourceId,
                SourceRevisionId = vc.SourceRevisionId,
                ChunkId = vc.ChunkId,
                SourceTitle = vc.SourceTitle,
                LocationLabel = vc.LocationLabel,
                PageNumber = vc.PageNumber,
                ClaimExcerpt = vc.ClaimExcerpt,
                ReviewStatus = vc.ReviewStatus,
                DisplayOrder = order++
            });
        }

        foreach (var ev in assembled.RetrievedAcademicEvidence)
        {
            assistantMsg.EvidenceLinks.Add(new ResearchMessageEvidence
            {
                Id = Guid.NewGuid(),
                ResearchMessageId = assistantMsg.Id,
                EvidenceRefId = ev.EvidenceRefId,
                SourceId = ev.SourceId,
                SourceRevisionId = ev.SourceRevisionId,
                ChunkId = ev.ChunkId,
                SourceTitle = ev.SourceTitle,
                LocationLabel = ev.LocationLabel,
                CosineSimilarity = ev.CosineSimilarity,
                PassageExcerpt = ev.RetrievedPassage.Length > 400 ? ev.RetrievedPassage[..400] + "…" : ev.RetrievedPassage
            });
        }

        await using (var saveRespCtx = await contextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false))
        {
            saveRespCtx.ResearchMessages.Add(assistantMsg);
            var conv = await saveRespCtx.ResearchConversations.FirstAsync(c => c.Id == request.ConversationId, CancellationToken.None).ConfigureAwait(false);
            conv.UpdatedUtc = assistantMsg.CreatedUtc;
            await saveRespCtx.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }

        CheckSession();
        logger.LogInformation(
            "Generated grounded research response {MessageId} (mode: {Mode}, validCitations: {Valid}, rejectedCitations: {Rejected}) for workspace {WorkspaceId}",
            assistantMsg.Id, request.Mode, validation.ValidCitations.Count, validation.RejectedCitationIds.Count, request.WorkspaceId);

        return new ResearchGenerationOutcome(
            Succeeded: true,
            UserMessage: MapMessage(userMsg, null, null, []),
            AssistantMessage: MapMessage(assistantMsg, null, null, []),
            ContextUsed: assembled,
            CitationValidation: validation,
            ErrorMessage: null);
    }

    public async Task<ResearchGenerationOutcome> RegenerateLastResponseAsync(
        Guid workspaceId,
        Guid conversationId,
        bool userAuthorizedExternalTransmission,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var lastUserMsg = await context.ResearchMessages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId &&
                        m.Role == ResearchMessageRole.User &&
                        context.ResearchConversations.Any(c => c.Id == m.ConversationId && c.WorkspaceId == workspaceId && c.ResearcherId == researcherId))
            .OrderByDescending(m => m.CreatedUtc)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (lastUserMsg is null)
        {
            return new ResearchGenerationOutcome(false, null, null, null, null, "No previous user prompt found to regenerate.");
        }

        return await SendMessageAsync(new SendResearchMessageRequest(
            ConversationId: conversationId,
            WorkspaceId: workspaceId,
            UserPrompt: lastUserMsg.Content,
            Mode: lastUserMsg.ContextMode,
            RequestType: lastUserMsg.RequestType,
            UserAuthorizedExternalTransmission: userAuthorizedExternalTransmission,
            SelectedSectionId: lastUserMsg.SelectedSectionId), cancellationToken).ConfigureAwait(false);
    }

    public async Task<ResearchGenerationOutcome> TransformMessageAsync(
        Guid workspaceId,
        Guid conversationId,
        Guid messageId,
        WritingTransformAction action,
        bool userAuthorizedExternalTransmission,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var target = await context.ResearchMessages
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == messageId && m.ConversationId == conversationId &&
                                      context.ResearchConversations.Any(c => c.Id == m.ConversationId && c.WorkspaceId == workspaceId && c.ResearcherId == researcherId),
                cancellationToken)
            .ConfigureAwait(false);

        if (target is null)
        {
            return new ResearchGenerationOutcome(false, null, null, null, null, "Target message not found in this workspace conversation.");
        }

        var instruction = action switch
        {
            WritingTransformAction.Expand =>
                "Expand the following academic research draft with clearer technical detail and logical transitions while preserving all verified facts and supplied evidence IDs without inventing any new citations:",
            WritingTransformAction.Shorten =>
                "Condense the following academic research draft into a tighter, more concise academic version while preserving all verified facts and supplied evidence IDs:",
            _ =>
                "Improve the clarity, coherence, and natural academic tone of the following research draft while strictly preserving its exact meaning, verified project facts, and supplied evidence IDs:"
        };

        return await SendMessageAsync(new SendResearchMessageRequest(
            ConversationId: conversationId,
            WorkspaceId: workspaceId,
            UserPrompt: $"{instruction}\n\n{target.Content}",
            Mode: ResearchContextMode.AcademicWritingImprovement,
            RequestType: ResearchRequestType.SectionDrafting,
            UserAuthorizedExternalTransmission: userAuthorizedExternalTransmission,
            SelectedSectionId: target.SelectedSectionId), cancellationToken).ConfigureAwait(false);
    }

    private static (string ResponseText, IReadOnlyList<string> ClaimedIds, IReadOnlyList<string> Missing, IReadOnlyList<string> Unsupported, IReadOnlyList<string> FollowUps)
        ParseStructuredPayload(string rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return ("(The AI provider returned an empty response.)", [], [], [], []);
        }

        var trimmed = rawContent.Trim();
        // Strip optional ```json ... ``` fences safely.
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = trimmed.IndexOf('\n');
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNl > 0 && lastFence > firstNl)
            {
                trimmed = trimmed[(firstNl + 1)..lastFence].Trim();
            }
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<StructuredAiPayload>(trimmed, JsonOptions);
            if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.ResponseText))
            {
                return (
                    parsed.ResponseText.Trim(),
                    parsed.ReferencedEvidenceIds ?? [],
                    parsed.MissingInformationWarnings ?? [],
                    parsed.UnsupportedClaims ?? [],
                    parsed.FollowUpSuggestions ?? []);
            }
        }
        catch (JsonException)
        {
            // Controlled recovery: return raw text cleanly without inventing any citations!
        }

        return (rawContent.Trim(), [], [], [], []);
    }

    private static ResearchConversationDetailDto MapDetail(
        ResearchConversation c,
        bool isWorkspaceArchived,
        Guid? activeTemplateId,
        int? activeTemplateRevision,
        Dictionary<Guid, Guid?> currentSourceRevs)
    {
        var messages = c.Messages
            .OrderBy(m => m.CreatedUtc)
            .Select(m => MapMessage(m, activeTemplateId, activeTemplateRevision, currentSourceRevs))
            .ToList();

        return new ResearchConversationDetailDto(
            c.Id, c.WorkspaceId, c.Title, c.DefaultMode, c.SelectedSectionId,
            c.LifecycleStatus, isWorkspaceArchived, c.CreatedUtc, c.UpdatedUtc, messages);
    }

    private static ResearchMessageDto MapMessage(
        ResearchMessage m,
        Guid? activeTemplateId,
        int? activeTemplateRevision,
        Dictionary<Guid, Guid?> currentSourceRevs)
    {
        var templateChanged = m.ActiveTemplateId.HasValue && activeTemplateId.HasValue &&
                              (m.ActiveTemplateId != activeTemplateId || m.ActiveTemplateRevision != activeTemplateRevision);

        var citations = m.Citations
            .OrderBy(a => a.DisplayOrder)
            .Select(a =>
            {
                var sourceOutdated = currentSourceRevs.TryGetValue(a.SourceId, out var curRev) && curRev != a.SourceRevisionId;
                return new CitationAnchorDto(
                    a.Id, a.EvidenceRefId, a.SourceId, a.SourceRevisionId, a.ChunkId,
                    a.SourceTitle, a.LocationLabel, a.PageNumber, a.ClaimExcerpt,
                    a.ReviewStatus, sourceOutdated);
            }).ToList();

        var isOutdated = templateChanged || citations.Any(c => c.IsPotentiallyOutdated);

        var evidenceLinks = m.EvidenceLinks
            .Select(e => new ResearchMessageEvidenceDto(
                e.EvidenceRefId, e.SourceId, e.SourceRevisionId, e.ChunkId,
                e.SourceTitle, e.LocationLabel, e.CosineSimilarity, e.PassageExcerpt))
            .ToList();

        return new ResearchMessageDto(
            m.Id, m.ConversationId, m.Role, m.Content, m.RequestType, m.ContextMode, m.ResponseStatus,
            m.ModelUsed, m.InputTokens, m.OutputTokens, m.EstimatedCostUsd, m.DurationMs,
            m.MissingInfoWarningsSummary, m.UnsupportedClaimsSummary, m.FollowUpSuggestionsSummary,
            m.StarterContextRevision, m.ActiveTemplateId, m.ActiveTemplateRevision, m.SelectedSectionId,
            m.RetrievalModeUsed, m.UsedKeywordFallback, isOutdated, m.CreatedUtc, citations, evidenceLinks);
    }

    private async Task<(Guid ResearcherId, bool IsWorkspaceArchived)> EnsureAuthorizedAsync(
        Guid workspaceId,
        bool requireEditable,
        CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var status = await ctx.Workspaces
            .AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => w.Status)
            .FirstAsync(cancellationToken)
            .ConfigureAwait(false);

        var isArchived = status == WorkspaceStatus.Archived;
        if (requireEditable && isArchived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before sending messages.");
        }

        return (currentUser.ResearcherId.Value, isArchived);
    }

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        return t.Length <= maxLen ? t : t[..maxLen];
    }
}
