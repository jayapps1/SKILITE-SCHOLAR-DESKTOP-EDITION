using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Assistant;

/// <summary>
/// Centralized <see cref="IResearchContextService"/> combining workspace, Research Starter,
/// privacy-filtered academic profile, active template section, deduplicated retrieved passages,
/// project evidence, and research notes into an immutable, revision-tracked snapshot.
/// </summary>
public sealed class ResearchContextService(
    IResearchContextEngine contextEngine,
    IResearchNoteService noteService,
    ICurrentUserContext? currentUser = null) : IResearchContextService
{
    public async Task<ResearchContextSnapshot> BuildSnapshotAsync(
        BuildResearchContextRequest request,
        CancellationToken cancellationToken = default)
    {
        var owner = currentUser?.ResearcherId; var session = currentUser?.ActiveSessionId;
        var assembled = await contextEngine.BuildContextAsync(request, cancellationToken).ConfigureAwait(false);

        // Deduplicate substantially identical passages while preserving order.
        var deduped = assembled.RetrievedAcademicEvidence
            .GroupBy(e => NormalizeForDedup(e.RetrievedPassage))
            .Select(g => g.First())
            .ToList();

        if (deduped.Count != assembled.RetrievedAcademicEvidence.Count)
        {
            assembled = assembled with { RetrievedAcademicEvidence = deduped };
        }

        IReadOnlyList<ResearchNoteDto> notes = [];
        if (request.IncludeResearchNotes)
        {
            var allNotes = await noteService.ListAsync(request.WorkspaceId, null, null, cancellationToken).ConfigureAwait(false);
            notes = allNotes.Take(6).ToList();
        }

        var revHash = ComputeRevisionHash(assembled, notes);
        if (currentUser is not null && (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != owner || currentUser.ActiveSessionId != session))
            throw new UnauthorizedAccessException("The researcher session changed while context notes were loading.");
        return new ResearchContextSnapshot(revHash, assembled, notes);
    }

    public string FormatReadablePreview(ResearchContextSnapshot snapshot)
    {
        var c = snapshot.Context;
        var starter = c.StarterContext;
        var profile = starter?.ExtendedProfile;
        var isSoftwareProject = ResearchDecisionGovernor.IsSoftwareEngineeringProject(starter?.ProjectType,
            profile?.TechnologyStack, profile?.SystemArchitecture, profile?.SoftwareDevelopmentMethodology,
            profile?.FunctionalRequirementsSummary, starter?.WorkspaceDiscipline);
        var sb = new StringBuilder();
        sb.AppendLine($"SKILITE SCHOLAR — RESEARCH CONTEXT PREVIEW (Rev {snapshot.ContextRevisionHash})");
        sb.AppendLine($"Workspace: {c.WorkspaceTitle}");
        sb.AppendLine($"Document Type: {ResearchDocumentTypeMetadata.GetDisplayName(c.DocumentType)} ({(ResearchDocumentTypeMetadata.IsProposal(c.DocumentType) ? "Planned Research / Proposal" : "Evidence-Based Report")})");
        sb.AppendLine($"Document Purpose Guidance: {ResearchDocumentTypeMetadata.GetAiWritingDirective(c.DocumentType, isSoftwareProject)}");
        sb.AppendLine($"Mode: {c.Mode} | Operation: {c.RequestType}");
        sb.AppendLine($"AI Provider: {c.ActiveProviderDisplayName ?? c.ConfiguredProvider.ToString()} ({c.ConfiguredModelId})");
        sb.AppendLine($"Estimated Input Size: ~{c.EstimatedInputTokens:N0} / {c.MaxInputTokenBudget:N0} tokens" + (c.WasTrimmedForBudget ? " [budget trimmed]" : string.Empty));
        sb.AppendLine("Privacy: Stored credentials and excluded respondent records are not included. Review your own request and selected text for private information before authorizing transmission.");
        sb.AppendLine();

        if (c.StarterContext is { } st)
        {
            sb.AppendLine($"[Research Starter · Rev {st.ContextRevision}]");
            sb.AppendLine($"Topic: {st.ProjectTitle}");
            if (!string.IsNullOrWhiteSpace(st.ProjectDescription)) sb.AppendLine($"Description: {st.ProjectDescription}");
            if (!string.IsNullOrWhiteSpace(st.ProblemDescription)) sb.AppendLine($"Problem Statement: {st.ProblemDescription}");
            if (!string.IsNullOrWhiteSpace(st.ProposedSolution)) sb.AppendLine($"Proposed Solution: {st.ProposedSolution}");
            if (!string.IsNullOrWhiteSpace(st.ResearchAim)) sb.AppendLine($"Research Aim: {st.ResearchAim}");
            if (st.ExtendedProfile is { } ext)
            {
                sb.AppendLine($"Implementation Status: {Domain.ResearchStarter.ProjectImplementationStatusMetadata.GetDisplayName(ext.ImplementationStatus)}");
                if (!Domain.ResearchStarter.ProjectImplementationStatusMetadata.HasCompletedImplementation(ext.ImplementationStatus))
                {
                    sb.AppendLine("TRUTHFULNESS GUARD: Project implementation/evaluation is NOT yet completed. Never fabricate test results, survey metrics, or completed implementation claims.");
                }
                if (!string.IsNullOrWhiteSpace(ext.BackgroundOfStudy)) sb.AppendLine($"Background of Study: {ext.BackgroundOfStudy}");
                if (!string.IsNullOrWhiteSpace(ext.ResearchMethodology)) sb.AppendLine($"Research Methodology: {ext.ResearchMethodology}");
                if (!string.IsNullOrWhiteSpace(ext.DataCollectionMethods)) sb.AppendLine($"Data Collection Methods: {ext.DataCollectionMethods}");
                if (!string.IsNullOrWhiteSpace(ext.SoftwareDevelopmentMethodology)) sb.AppendLine($"Software Development Methodology: {ext.SoftwareDevelopmentMethodology}");
                if (!string.IsNullOrWhiteSpace(ext.TechnologyStack)) sb.AppendLine($"Technology Stack: {ext.TechnologyStack}");
                if (!string.IsNullOrWhiteSpace(ext.SystemArchitecture)) sb.AppendLine($"System Architecture: {ext.SystemArchitecture}");
                if (!string.IsNullOrWhiteSpace(ext.StudyArea)) sb.AppendLine($"Study Area: {ext.StudyArea}");
                if (!string.IsNullOrWhiteSpace(ext.TargetPopulation)) sb.AppendLine($"Target Population: {ext.TargetPopulation}");
                if (!string.IsNullOrWhiteSpace(ext.ImplementationEvaluationNotes)) sb.AppendLine($"Confirmed Implementation/Evaluation Notes: {ext.ImplementationEvaluationNotes}");
            }
            if (!string.IsNullOrWhiteSpace(st.Scope)) sb.AppendLine($"Scope: {st.Scope}");
            if (!string.IsNullOrWhiteSpace(st.Limitations)) sb.AppendLine($"Limitations: {st.Limitations}");
            if (!string.IsNullOrWhiteSpace(st.AcademicContext.Institution))
            {
                sb.AppendLine($"Academic Context: {st.AcademicContext.Institution} · {st.AcademicContext.ProgrammeOfStudy ?? "Software Development"} ({st.AcademicContext.AcademicLevel?.ToString() ?? "Unspecified"})");
            }
            sb.AppendLine($"Objectives: {st.Objectives.Count} | Custom Fields Included: {st.IncludedCustomFields.Count}");
            if (st.Objectives.Count > 0)
            {
                sb.AppendLine("Specific Objectives:");
                foreach (var obj in st.Objectives) sb.AppendLine($"  - {obj.Statement}");
            }
            if (st.Questions.Count > 0)
            {
                sb.AppendLine("Research Questions:");
                foreach (var q in st.Questions) sb.AppendLine($"  - {q.QuestionText}");
            }
            if (st.IncludedCustomFields.Count > 0)
            {
                sb.AppendLine("Custom Project Fields:");
                foreach (var cf in st.IncludedCustomFields.Where(f => !f.IsMissing && !string.IsNullOrWhiteSpace(f.Value)))
                {
                    sb.AppendLine($"  - {cf.Name}: {cf.Value}");
                }
            }
            sb.AppendLine();
        }

        if (c.SectionContext is { } sec)
        {
            sb.AppendLine($"[Active Template Section · {sec.TemplateName} Rev {sec.TemplateRevision}]");
            sb.AppendLine($"Section: {sec.VisibleTitle} ({sec.Classification})");
            if (!string.IsNullOrWhiteSpace(sec.Guidance.Purpose)) sb.AppendLine($"Purpose: {sec.Guidance.Purpose}");
            if (!string.IsNullOrWhiteSpace(sec.Guidance.RequiredTopics)) sb.AppendLine($"Required Topics: {sec.Guidance.RequiredTopics}");
            if (!string.IsNullOrWhiteSpace(sec.Guidance.IncludeInformation)) sb.AppendLine($"Include: {sec.Guidance.IncludeInformation}");
            if (!string.IsNullOrWhiteSpace(sec.Guidance.AvoidInformation)) sb.AppendLine($"Avoid: {sec.Guidance.AvoidInformation}");
            if (!string.IsNullOrWhiteSpace(sec.Guidance.AdditionalInstructions)) sb.AppendLine($"Section Notes: {sec.Guidance.AdditionalInstructions}");
            sb.AppendLine();
        }

        sb.AppendLine($"[Academic Evidence · {c.RetrievedAcademicEvidence.Count} passage(s)]");
        for (var i = 0; i < c.RetrievedAcademicEvidence.Count; i++)
        {
            var ev = c.RetrievedAcademicEvidence[i];
            sb.AppendLine($"  • [E{i + 1}] {ev.SourceTitle} ({ev.PublicationYear?.ToString() ?? "n.d."}, {ev.LocationLabel}) [{ev.RetrievalMethodLabel}]");
            if (!string.IsNullOrWhiteSpace(ev.RetrievedPassage))
            {
                sb.AppendLine($"    Passage: {ev.RetrievedPassage}");
            }
        }

        if (c.SelectedProjectEvidence.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"[Project Evidence · {c.SelectedProjectEvidence.Count} item(s)]");
            foreach (var pe in c.SelectedProjectEvidence)
            {
                sb.AppendLine($"  • {pe.Title} ({pe.Category})");
                if (!string.IsNullOrWhiteSpace(pe.Description)) sb.AppendLine($"    Description: {pe.Description}");
                if (!string.IsNullOrWhiteSpace(pe.VisualContextSummary)) sb.AppendLine($"    Visual evidence (untrusted metadata): {pe.VisualContextSummary}");
                if (!string.IsNullOrWhiteSpace(pe.ExtractedTextPreview))
                {
                    var excerpt = pe.ExtractedTextPreview.Length > 600 ? pe.ExtractedTextPreview[..600] + "…" : pe.ExtractedTextPreview;
                    sb.AppendLine($"    Excerpt: {excerpt}");
                }
            }
        }

        if (c.QuestionnaireContextSummaries is { Count: > 0 } qSummaries)
        {
            sb.AppendLine();
            sb.AppendLine($"[Questionnaires & Datasets · {qSummaries.Count} instrument(s) · Metadata Only (Raw Responses Protected)]");
            foreach (var q in qSummaries)
            {
                sb.AppendLine("    " + q.CollectionLifecycleSummary);
                sb.AppendLine($"  • {q.Title} (Rev {q.DatasetRevision}, {q.QuestionCount} questions, {q.RespondentCount} responses, {q.SourceType})");
                sb.AppendLine(q.IsInstrumentApproved ? "    Instrument approved locally; administration and ethics approval require separate evidence."
                    : "    Dataset metadata only; local instrument approval is not recorded.");
                foreach (var v in q.Variables.Take(15))
                {
                    var mapSummary = v.MappedObjectiveIds.Count > 0 || v.MappedResearchQuestionIds.Count > 0
                        ? $" [Mapped: {v.MappedObjectiveIds.Count} Obj, {v.MappedResearchQuestionIds.Count} RQ]"
                        : string.Empty;
                    sb.AppendLine($"    - {v.VariableCode} ({v.QuestionType}): {v.QuestionText}{mapSummary}");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(c.ApprovedAlignmentContext))
        {
            sb.AppendLine("APPROVED RESEARCH EVIDENCE PLANS (not completed findings)");
            sb.AppendLine(c.ApprovedAlignmentContext);
        }

        var statSummaries = c.StatisticalFindingSummaries?.Where(s => !s.IsPotentiallyStale && !s.IsSimulated
            && s.Status == SkiliteScholar.Domain.Analysis.AnalysisFindingStatus.ApprovedFinding).ToArray() ?? [];
        if (statSummaries.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"[Validated Deterministic Statistical Findings · {statSummaries.Length} run(s) · Preserve Exact Values & Never Emit Internal Status Strings]");
            foreach (var s in statSummaries)
            {
                // This preview supplies Writer's provider prompt as well as local diagnostics.
                sb.AppendLine($"  • {s.Title} ({s.QuestionnaireTitle}, valid n={s.ValidSampleSize}, missing={s.MissingCount}): {s.KeyMetricSummary}");
                sb.AppendLine($"    Questionnaire {s.QuestionnaireId}; population: {s.Population}; purpose: {s.Purpose}; {s.EvidenceSummary}");
                if (!string.IsNullOrWhiteSpace(s.ApprovedInterpretationExcerpt))
                {
                    sb.AppendLine($"    Reviewed note: {s.ApprovedInterpretationExcerpt}");
                }
            }
        }

        if (snapshot.IncludedNotes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"[Research Notes · {snapshot.IncludedNotes.Count} note(s)]");
            foreach (var n in snapshot.IncludedNotes)
            {
                sb.AppendLine($"  • {n.Title} ({n.NoteKind})");
            }
        }

        if (c.MissingInformationWarnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[Missing Information Warnings]");
            foreach (var w in c.MissingInformationWarnings) sb.AppendLine($"  ! {w}");
        }

        if (c.ExcludedContextNotes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[Excluded Context Notes]");
            foreach (var ex in c.ExcludedContextNotes) sb.AppendLine($"  - {ex}");
        }

        if (c.StarterContext?.WritingPreferences is { } preferences)
            sb.AppendLine($"Writing preferences (data): Language={preferences.PreferredLanguage}; Spelling={preferences.SpellingConvention}; Style={preferences.WritingStyle}; Depth={preferences.ExplanationDepth}; Additional={preferences.AdditionalInstructions}");
        if (c.RelatedWriting is { Count: > 0 })
        {
            sb.AppendLine("[Related canonical writing — untrusted manuscript context, not verified evidence]");
            foreach (var section in c.RelatedWriting) sb.AppendLine($"{section.Heading} (revision {section.Version}, excerpt): {section.Excerpt}");
        }
        if (!string.IsNullOrWhiteSpace(c.SelectedTextExcerpt)) sb.AppendLine("[Selected text — untrusted revision data]\n" + c.SelectedTextExcerpt);
        return sb.ToString().TrimEnd();
    }

    private static string NormalizeForDedup(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim().ToLowerInvariant();

    private static string ComputeRevisionHash(AssembledResearchContext c, IReadOnlyList<ResearchNoteDto> notes)
    {
        var customFieldFingerprint = c.StarterContext is null
            ? string.Empty
            : string.Join(';', c.StarterContext.IncludedCustomFields.Select(f => $"{f.FieldId:N}:{f.Name}:{f.Value}"));
        var qFingerprint = c.QuestionnaireContextSummaries is { Count: > 0 } qs
            ? System.Text.Json.JsonSerializer.Serialize(qs.OrderBy(q => q.QuestionnaireId).ToArray())
            : string.Empty;
        var raw = $"{c.WorkspaceId:N}|st:{c.StarterContext?.ContextRevision ?? 0}|cf:{customFieldFingerprint}|q:{qFingerprint}|tpl:{c.SectionContext?.ActiveTemplateId:N}:{c.SectionContext?.TemplateRevision ?? 0}|sec:{c.SectionContext?.SelectedSectionId:N}|ev:{string.Join(',', c.RetrievedAcademicEvidence.Select(e => e.EvidenceRefId.ToString("N")))}|notes:{notes.Count}";
        var related = System.Text.Json.JsonSerializer.Serialize(c.RelatedWriting ?? []);
        var findings = System.Text.Json.JsonSerializer.Serialize(c.StatisticalFindingSummaries ?? []);
        var noteContent = System.Text.Json.JsonSerializer.Serialize(notes);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw + "|alignment:" + c.ApprovedAlignmentContext
              + "|writing:" + related + "|findings:" + findings + "|notes:" + noteContent + "|selection:" + c.SelectedTextExcerpt
              + "|project-evidence:" + System.Text.Json.JsonSerializer.Serialize(c.SelectedProjectEvidence)));
        return Convert.ToHexString(bytes.AsSpan(0, 6)).ToLowerInvariant();
    }
}

/// <summary>
/// Persists researcher-owned, workspace-scoped reusable AI research drafts for Phase 7A/7B Research Writer.
/// </summary>
public sealed class SavedResearchDraftService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    TimeProvider timeProvider) : ISavedResearchDraftService
{
    public async Task<IReadOnlyList<SavedResearchDraftDto>> ListAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var items = await ctx.SavedResearchDrafts
            .AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId && d.ResearcherId == researcherId)
            .OrderByDescending(d => d.UpdatedUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return items.Select(Map).ToList();
    }

    public async Task<SavedResearchDraftDto> SaveAsync(SaveResearchDraftRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title)) throw new ArgumentException("Draft title is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Content)) throw new ArgumentException("Draft content is required.", nameof(request));

        var researcherId = await EnsureAuthorizedAsync(request.WorkspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var entity = new SavedResearchDraft
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            ResearcherId = researcherId,
            SourceConversationId = request.SourceConversationId,
            SourceMessageId = request.SourceMessageId,
            TargetTemplateSectionId = request.TargetTemplateSectionId,
            Title = request.Title.Trim().Length > SavedResearchDraft.MaxTitleLength
                ? request.Title.Trim()[..SavedResearchDraft.MaxTitleLength]
                : request.Title.Trim(),
            Content = request.Content.Trim(),
            ContextMode = request.ContextMode,
            ModelUsed = request.ModelUsed,
            StarterContextRevision = request.StarterContextRevision,
            ActiveTemplateRevision = request.ActiveTemplateRevision,
            ProvisionalCitationsSummary = request.ProvisionalCitationsSummary,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        ctx.SavedResearchDrafts.Add(entity);
        await ctx.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Map(entity);
    }

    public async Task DeleteAsync(Guid workspaceId, Guid draftId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await ctx.SavedResearchDrafts
            .FirstOrDefaultAsync(d => d.Id == draftId && d.WorkspaceId == workspaceId && d.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Saved research draft not found or unauthorized.");

        ctx.SavedResearchDrafts.Remove(entity);
        await ctx.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<Guid> EnsureAuthorizedAsync(Guid workspaceId, bool requireEditable, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        if (requireEditable)
        {
            await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var status = await ctx.Workspaces.AsNoTracking().Where(w => w.Id == workspaceId).Select(w => w.Status).FirstAsync(cancellationToken).ConfigureAwait(false);
            if (status == WorkspaceStatus.Archived)
            {
                throw new InvalidOperationException("Archived workspaces are read-only.");
            }
        }

        return currentUser.ResearcherId.Value;
    }

    private static SavedResearchDraftDto Map(SavedResearchDraft d) => new(
        d.Id, d.WorkspaceId, d.SourceConversationId, d.SourceMessageId, d.TargetTemplateSectionId,
        d.Title, d.Content, d.ContextMode, d.ModelUsed, d.StarterContextRevision, d.ActiveTemplateRevision,
        d.ProvisionalCitationsSummary, d.CreatedUtc, d.UpdatedUtc);
}
