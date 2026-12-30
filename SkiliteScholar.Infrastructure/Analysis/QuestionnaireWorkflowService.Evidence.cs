using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Infrastructure.Analysis;

public sealed partial class QuestionnaireWorkflowService
{
    /// <summary>
    /// Lightweight section-specific readiness over existing instruments and saved findings. It is
    /// not a semantic mapping engine and cannot promote a suggested relationship to approval.
    /// Only owned aggregate results, never respondent text, are returned to Writer context selection.
    /// </summary>
    public async Task<QuestionnaireEvidenceReadiness> GetEvidenceReadinessAsync(Guid workspaceId, Guid sectionId,
        CancellationToken cancellationToken = default)
    {
        var actor = Actor(); await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.Workspaces.AnyAsync(w => w.Id == workspaceId && w.OwnerResearcherId == actor, cancellationToken).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The requested evidence workspace is unavailable.");
        var section = await db.ResearchDocumentSections.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sectionId
            && !s.IsArchivedByTemplateSync && db.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == workspaceId), cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The requested report section is outside this workspace.");
        var instruments = await db.ResearchQuestionnaires.AsNoTracking().Include(q => q.Questions).ThenInclude(i => i.Mappings)
            .Where(q => q.WorkspaceId == workspaceId && q.ResearcherId == actor && q.Status != QuestionnaireStatus.Archived)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var mapped = instruments.Where(q => q.Questions.Any(i => i.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual
            && i.Mappings.Any(m => m.TemplateSectionId == section.TemplateSectionId && section.TemplateSectionId.HasValue))).ToArray();
        var empirical = section.Classification is SectionClassification.Results or SectionClassification.Conclusion or SectionClassification.Recommendations
            || (section.Classification is SectionClassification.Custom or SectionClassification.Chapter or SectionClassification.Testing) && Regex.IsMatch(section.Title, @"\b(results?|findings?|discussion|evaluation|data\s+analysis)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var limitations = new List<string>
        {
            "Readiness uses saved instrument purpose, template meaning and reviewed relationships; it does not certify objective achievement or methodological sufficiency.",
            "Independent instruments retain independent denominators. No participant overlap, causal claim or statistical significance is inferred."
        };
        var methodology = await db.ResearchStarters.AsNoTracking().Where(s => s.WorkspaceId == workspaceId)
            .Select(s => s.ResearchMethodology).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? "";
        var explicitlyIndependent = Regex.IsMatch(methodology, @"\b(?:no|without|does\s+not\s+use)\s+(?:a\s+|any\s+)?(?:questionnaires?|surveys?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var questionnaireMethod = !explicitlyIndependent && Regex.IsMatch(methodology, @"\b(?:questionnaires?|surveys?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var planJson = await db.ResearchAlignmentEntries.AsNoTracking().Where(e => e.WorkspaceId == workspaceId && e.ResearcherId == actor
            && e.Kind == AlignmentComponentKind.Instrument && (e.Status == AlignmentReviewStatus.Approved || e.Status == AlignmentReviewStatus.Manual))
            .Select(e => e.DetailsJson).ToListAsync(cancellationToken).ConfigureAwait(false);
        var approvedQuestionnairePlan = planJson.Any(json =>
        {
            try { return JsonSerializer.Deserialize<SkiliteScholar.Application.ResearchStarter.AlignmentSuggestion>(json,
                SkiliteScholar.Infrastructure.ResearchStarter.ResearchAlignmentService.Json)?.Instrument?.InstrumentType?.Contains("questionnaire", StringComparison.OrdinalIgnoreCase) == true; }
            catch (JsonException) { return false; }
        });
        QuestionnaireEvidenceReadiness Result(QuestionnaireEvidenceReadinessState state, bool required, string message,
            IReadOnlyList<QuestionnaireEvidenceInstrument>? selected = null, IReadOnlyList<Guid>? approved = null)
        {
            CheckActor(actor);
            return new(workspaceId, sectionId, state, required, message, selected ?? [], approved ?? [], limitations);
        }
        if (explicitlyIndependent && mapped.Length > 0)
            return Result(QuestionnaireEvidenceReadinessState.Conflicting, true,
                "A reviewed questionnaire relationship conflicts with the declared methodology. Review the study design and section relationships before using empirical claims.");
        if ((!empirical && mapped.Length == 0) || explicitlyIndependent || instruments.Count == 0 && !questionnaireMethod && !approvedQuestionnairePlan)
            return Result(QuestionnaireEvidenceReadinessState.Unnecessary, false,
                "This section has no established questionnaire evidence requirement. Continue with the appropriate approved research evidence.");
        if (instruments.Count == 0)
            return Result(QuestionnaireEvidenceReadinessState.Unavailable, true,
                "The approved study design calls for questionnaire evidence, but no questionnaire responses are available. Create or import the instrument, or use other appropriate approved evidence.");

        var relevant = mapped.Length > 0 ? mapped : instruments.ToArray();
        // A documented instrument purpose can narrow a named institutional section without inventing an academic link.
        if (mapped.Length == 0 && section.Classification is SectionClassification.Custom or SectionClassification.Chapter or SectionClassification.Testing)
        {
            var words = Regex.Matches(section.Title.ToLowerInvariant(), @"[\p{L}]{4,}").Select(m => m.Value)
                .Except(["research", "study", "analysis", "results", "findings", "discussion"]).ToArray();
            var purposeMatches = relevant.Where(q => words.Any(w => (q.ResearchPurpose ?? "").Contains(w, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (purposeMatches.Length > 0) relevant = purposeMatches;
        }

        var summaries = new List<QuestionnaireEvidenceInstrument>(); var approvedIds = new List<Guid>();
        var anyAnalysed = false; var anyStale = false; var anyReview = false; var anyConflict = false;
        var genuine = 0; var totalResponses = 0;
        foreach (var instrument in relevant)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var q = await LoadAsync(db, workspaceId, instrument.Id, actor, false, cancellationToken).ConfigureAwait(false);
            var runs = await OwnedRunsAsync(db, q, actor, cancellationToken).ConfigureAwait(false);
            var simulated = SkiliteScholar.Application.Questionnaires.QuestionnaireClassification.IsSimulated(q);
            var groups = runs.Where(r => QuestionnaireWorkflowRecords.IsAggregate(r.ParametersJson)).ToDictionary(r => r.Id);
            var currentCount = 0; var currentAnalysis = false;
            var freshness = new Dictionary<Guid, bool>();
            foreach (var group in groups.Values)
            {
                var metadata = QuestionnaireWorkflowRecords.Read(group.ParametersJson)!;
                var calculation = CalculationFingerprint(q, metadata.IncludeSimulated, metadata.ExcludePotentialDuplicates);
                var review = await ReviewFingerprintAsync(db, q, calculation, cancellationToken).ConfigureAwait(false);
                freshness[group.Id] = group.DatasetRevisionAtRun == q.DatasetRevision && calculation == metadata.CalculationFingerprint && review == metadata.ReviewFingerprint;
                currentAnalysis |= freshness[group.Id];
            }
            var staleForInstrument = freshness.Values.Any(current => !current);
            foreach (var run in runs.Where(r => !QuestionnaireWorkflowRecords.IsAggregate(r.ParametersJson)))
            {
                StatisticalAnalysisResultDto? value;
                try { value = JsonSerializer.Deserialize<StatisticalAnalysisResultDto>(run.ResultsJson, Json); }
                catch (JsonException) { anyConflict = true; continue; }
                if (value is null || !value.Succeeded || value.ValidCount == 0) continue;
                var child = QuestionnaireWorkflowRecords.Read(run.ParametersJson);
                var current = run.DatasetRevisionAtRun == q.DatasetRevision && (child is null || freshness.GetValueOrDefault(child.GroupId));
                currentAnalysis |= current;
                if (!current) { staleForInstrument = true; continue; }
                if (run.Status != AnalysisFindingStatus.ApprovedFinding) { anyReview = true; continue; }
                if (simulated || value.IsSimulated || child?.IncludedInReport == false) continue;
                if (value.WorkspaceId != workspaceId || value.QuestionnaireId != q.Id) { anyConflict = true; continue; }
                approvedIds.Add(run.Id); currentCount++;
            }
            anyAnalysed |= runs.Count > 0; totalResponses += q.Respondents.Count;
            anyStale |= staleForInstrument && !currentAnalysis;
            if (!simulated) genuine++;
            summaries.Add(new(q.Id, q.Title, q.Respondents.Count, simulated, currentAnalysis, currentCount));
        }
        if (approvedIds.Count > 0)
            return Result(QuestionnaireEvidenceReadinessState.ApprovedCurrent, true,
                "Approved and current questionnaire findings are available for this section. Other drafts and outdated findings remain excluded.", summaries, approvedIds.Distinct().ToArray());
        if (genuine == 0)
            return Result(QuestionnaireEvidenceReadinessState.Simulated, true,
                "SIMULATED TEST DATA — NOT FOR EMPIRICAL SUBMISSION. Test findings cannot establish genuine research evidence.", summaries);
        if (anyConflict)
            return Result(QuestionnaireEvidenceReadinessState.Conflicting, true, "Some saved evidence is inconsistent or unavailable. Review the source before using it in Writer.", summaries);
        if (anyStale)
            return Result(QuestionnaireEvidenceReadinessState.Outdated, true, "Relevant saved findings are outdated. Refresh analysis and review current results before report use.", summaries);
        if (anyReview || anyAnalysed)
            return Result(QuestionnaireEvidenceReadinessState.NeedsReview, true, "Analysis is saved, but appropriate findings still require review and approval.", summaries);
        if (totalResponses > 0)
            return Result(QuestionnaireEvidenceReadinessState.NotAnalysed, true, "Relevant questionnaire responses are available but have not yet been analysed.", summaries);
        return Result(QuestionnaireEvidenceReadinessState.Unavailable, true, "The relevant questionnaire has no available responses. Collect data or continue using other appropriate approved evidence.", summaries);
    }
}
