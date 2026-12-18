using System.Text;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Infrastructure.Templates;

/// <summary>
/// Builds immutable, locally composed section context snapshots combining the active template's
/// section guidance, resolved writing preference inheritance, mapped Research Starter fields,
/// and linked research objectives/questions (flagging any stale/deleted objective IDs).
/// </summary>
public sealed class ResearchTemplateContextService(
    IResearchTemplateService templateService,
    IResearchStarterService starterService,
    ICurrentUserContext currentUser,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider) : IResearchTemplateContextService
{
    public async Task<TemplateSectionContextSnapshot?> BuildSectionContextAsync(
        Guid workspaceId,
        Guid sectionId,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        var researcherId = currentUser.ResearcherId.Value;
        var template = await templateService.GetActiveForWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return null;
        }

        var section = template.Sections.FirstOrDefault(s => s.Id == sectionId);
        if (section is null)
        {
            return null;
        }

        var starter = await starterService.GetForWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var starterRev = starter?.ContextRevision ?? 0;

        var cacheKey = $"tplctx:{template.Id:N}:rev:{template.Revision}:sec:{section.Id:N}:srev:{starterRev}";

        var snapshot = await memoryCache.GetOrCreateAsync(
            cacheKey,
            _ => Task.FromResult(ComposeSnapshot(workspaceId, template, section, starter)),
            new MemoryCacheEntryOptions
            {
                ResearcherId = researcherId,
                WorkspaceId = workspaceId,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10),
                Size = 2
            },
            cancellationToken).ConfigureAwait(false);

        if (!currentUser.IsAuthenticated || currentUser.ResearcherId != researcherId)
        {
            throw new UnauthorizedAccessException("Researcher session changed before template context generation completed.");
        }

        return snapshot;
    }

    public string FormatAsReadableText(TemplateSectionContextSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var sb = new StringBuilder();
        sb.AppendLine("SKILITE SCHOLAR — LOCAL TEMPLATE SECTION CONTEXT SNAPSHOT");
        sb.AppendLine($"Template: {snapshot.TemplateName} (Rev {snapshot.TemplateRevision})");
        sb.AppendLine($"Section: {snapshot.VisibleTitle} [{snapshot.Classification}]");
        sb.AppendLine($"Hierarchy: {string.Join(" › ", snapshot.SectionHierarchyPath)}");
        sb.AppendLine("Notice: Generated locally. No data has been sent to any AI provider.");
        sb.AppendLine();

        sb.AppendLine("== SECTION GUIDANCE ==");
        AppendIf(sb, "Purpose", snapshot.Guidance.Purpose);
        AppendIf(sb, "Required Topics", snapshot.Guidance.RequiredTopics);
        AppendIf(sb, "Include", snapshot.Guidance.IncludeInformation);
        AppendIf(sb, "Avoid", snapshot.Guidance.AvoidInformation);
        if (snapshot.Guidance.TargetWordCount.HasValue)
        {
            sb.AppendLine($"Target Word Count: {snapshot.Guidance.TargetWordCount} (Min: {snapshot.Guidance.MinWordCount?.ToString() ?? "—"}, Max: {snapshot.Guidance.MaxWordCount?.ToString() ?? "—"})");
        }

        sb.AppendLine($"Citations Required: {snapshot.Guidance.RequireCitations} | Academic Sources: {snapshot.Guidance.RequireAcademicSources} | Project Evidence: {snapshot.Guidance.RequireProjectEvidence}");
        AppendIf(sb, "Diagrams / Tables", snapshot.Guidance.DiagramOrTableExpectations);
        AppendIf(sb, "Additional Instructions", snapshot.Guidance.AdditionalInstructions);
        sb.AppendLine();

        sb.AppendLine("== RESOLVED WRITING PREFERENCES ==");
        sb.AppendLine($"Language: {snapshot.ResolvedWritingPreferences.PreferredLanguage} | Style: {snapshot.ResolvedWritingPreferences.WritingStyle} | Spelling: {snapshot.ResolvedWritingPreferences.SpellingConvention} | Depth: {snapshot.ResolvedWritingPreferences.ExplanationDepth}");
        sb.AppendLine();

        if (snapshot.LinkedObjectives.Count > 0)
        {
            sb.AppendLine("== LINKED RESEARCH OBJECTIVES ==");
            foreach (var obj in snapshot.LinkedObjectives)
            {
                sb.AppendLine($"  - {obj.Statement}");
            }

            sb.AppendLine();
        }

        if (snapshot.ResolvedCustomFields.Count > 0)
        {
            sb.AppendLine("== SECTION CUSTOM FIELDS ==");
            foreach (var f in snapshot.ResolvedCustomFields)
            {
                sb.AppendLine($"  - {f.Name} ({f.ValueSource}): {(f.IsMissing ? "[Missing]" : f.ResolvedValue)}");
            }

            sb.AppendLine();
        }

        if (snapshot.MissingInformationWarnings.Count > 0)
        {
            sb.AppendLine("== WARNINGS ==");
            foreach (var w in snapshot.MissingInformationWarnings)
            {
                sb.AppendLine($"  ! {w}");
            }
        }

        return sb.ToString();
    }

    private TemplateSectionContextSnapshot ComposeSnapshot(
        Guid workspaceId,
        ResearchTemplateDto template,
        TemplateSectionDto section,
        ResearchStarterDto? starter)
    {
        var byId = template.Sections.ToDictionary(s => s.Id);
        var path = new List<string>();
        var cursor = section;
        while (cursor is not null)
        {
            path.Insert(0, cursor.DisplayTitle);
            cursor = cursor.ParentSectionId.HasValue && byId.TryGetValue(cursor.ParentSectionId.Value, out var p) ? p : null;
        }

        // Resolve writing preferences: explicit section overrides take precedence over workspace defaults.
        var baseWriting = starter?.WritingPreferences ?? WritingPreferencesDto.Default;
        var resolvedWriting = baseWriting with
        {
            WritingStyle = section.Guidance.WritingStyleOverride ?? baseWriting.WritingStyle,
            ExplanationDepth = section.Guidance.ExplanationDepthOverride ?? baseWriting.ExplanationDepth
        };

        var warnings = new List<string>();
        var starterObjectives = starter?.Objectives.ToDictionary(o => o.Id) ?? new Dictionary<Guid, ResearchObjectiveDto>();
        var starterQuestions = starter?.Questions.ToDictionary(q => q.Id) ?? new Dictionary<Guid, ResearchQuestionDto>();

        var linkedObjectives = new List<ResearchObjectiveDto>();
        var staleObjectiveIds = new List<Guid>();
        foreach (var objId in section.Guidance.LinkedObjectiveIds)
        {
            if (starterObjectives.TryGetValue(objId, out var obj))
            {
                linkedObjectives.Add(obj);
            }
            else
            {
                staleObjectiveIds.Add(objId);
                warnings.Add($"Linked research objective ({objId:N}) no longer exists in the Research Starter and should be updated.");
            }
        }

        var linkedQuestions = section.Guidance.LinkedQuestionIds
            .Where(starterQuestions.ContainsKey)
            .Select(id => starterQuestions[id])
            .ToList();

        // Resolve section custom fields (including mapped Research Starter inheritance vs local overrides).
        var starterFieldsById = starter?.CustomFields.ToDictionary(f => f.Id) ?? new Dictionary<Guid, ResearchCustomFieldDto>();
        var resolvedFields = new List<ResolvedSectionFieldEntry>();

        foreach (var field in section.CustomFields.Where(f => f.Status == CustomFieldStatus.Active && f.IncludeInAiContext))
        {
            string? value = field.SerializedValue;
            string source = "Section field";

            if (!field.OverrideMappedValue)
            {
                if (field.MappedStarterFieldId.HasValue && starterFieldsById.TryGetValue(field.MappedStarterFieldId.Value, out var mappedField))
                {
                    value = mappedField.SerializedValue;
                    source = $"Inherited from Research Starter field \"{mappedField.Name}\"";
                }
                else if (!string.IsNullOrWhiteSpace(field.MappedStarterPropertyName) && starter is not null)
                {
                    value = ResolveStarterProperty(starter, field.MappedStarterPropertyName);
                    source = $"Inherited from Research Starter ({field.MappedStarterPropertyName})";
                }
            }
            else if (field.MappedStarterFieldId.HasValue || !string.IsNullOrWhiteSpace(field.MappedStarterPropertyName))
            {
                source = "Local section override";
            }

            var missing = string.IsNullOrWhiteSpace(value);
            if (missing && field.IsRequired)
            {
                warnings.Add($"Required section field \"{field.Name}\" has no value.");
            }

            resolvedFields.Add(new ResolvedSectionFieldEntry(field.Id, field.Name, field.FieldType, value, source, missing));
        }

        if (section.Guidance.IncludeResearchStarterContext && starter is null)
        {
            warnings.Add("Research Starter has not been configured yet for this workspace.");
        }

        return new TemplateSectionContextSnapshot(
            WorkspaceId: workspaceId,
            ActiveTemplateId: template.Id,
            TemplateName: template.Name,
            TemplateRevision: template.Revision,
            SelectedSectionId: section.Id,
            DisplayNumber: section.DisplayNumber,
            VisibleTitle: section.DisplayTitle,
            Classification: section.Classification,
            SectionHierarchyPath: path,
            Guidance: section.Guidance,
            ResolvedWritingPreferences: resolvedWriting,
            LinkedObjectives: linkedObjectives,
            LinkedQuestions: linkedQuestions,
            StaleObjectiveIds: staleObjectiveIds,
            ResolvedCustomFields: resolvedFields,
            MissingInformationWarnings: warnings,
            GeneratedUtc: timeProvider.GetUtcNow().UtcDateTime);
    }

    private static string? ResolveStarterProperty(ResearchStarterDto starter, string propertyName) => propertyName switch
    {
        nameof(ResearchStarterDto.ProjectTitle) => starter.ProjectTitle,
        nameof(ResearchStarterDto.ProjectDescription) => starter.ProjectDescription,
        nameof(ResearchStarterDto.ProblemDescription) => starter.ProblemDescription,
        nameof(ResearchStarterDto.ProposedSolution) => starter.ProposedSolution,
        nameof(ResearchStarterDto.ResearchAim) => starter.ResearchAim,
        nameof(ResearchStarterDto.Scope) => starter.Scope,
        nameof(ResearchStarterDto.Limitations) => starter.Limitations,
        nameof(ResearchStarterDto.ExpectedOutcomes) => starter.ExpectedOutcomes,
        _ => null
    };

    private static void AppendIf(StringBuilder sb, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) sb.AppendLine($"{label}: {value}");
    }
}
