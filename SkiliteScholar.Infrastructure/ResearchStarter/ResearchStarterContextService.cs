using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Infrastructure.ResearchStarter;

/// <summary>
/// Builds immutable, PII-free local Research Context Snapshots for future templates, RAG and AI writing.
/// Never transmits data externally and never includes personal identifiers or credentials.
/// </summary>
public sealed class ResearchStarterContextService(
    IResearchStarterService starterService,
    IUserProfileService profileService,
    ICurrentUserContext currentUser,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider) : IResearchStarterContextService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<ResearchStarterContextSnapshot?> BuildSnapshotAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        var researcherId = currentUser.ResearcherId.Value;
        var starter = await starterService.GetForWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        if (starter is null)
        {
            return null;
        }

        var cacheKey = CacheKeyBuilder.ForResearchContext(workspaceId, templateRevision: 0, researchContextRevision: starter.ContextRevision);

        var snapshot = await memoryCache.GetOrCreateAsync(
            cacheKey,
            async ct =>
            {
                // AcademicContextSnapshot explicitly excludes phone, email, student index number and credentials.
                var academic = await profileService.GetAcademicContextForResearchAsync(ct).ConfigureAwait(false);

                var includedFields = starter.CustomFields
                    .Where(f => f.Status == CustomFieldStatus.Active && f.IncludeInAiContext)
                    .OrderBy(f => f.DisplayOrder)
                    .Select(f =>
                    {
                        var formatted = FormatFieldValue(f.FieldType, f.SerializedValue);
                        // Never treat unmodified instructional placeholder descriptions as researcher-supplied content.
                        var effectiveValue = !string.IsNullOrWhiteSpace(formatted) && !IsUnmodifiedSuggestedPlaceholder(f.Name, formatted)
                            ? formatted
                            : null;
                        return new ContextCustomFieldEntry(
                            f.Id,
                            f.Name,
                            f.FieldType,
                            effectiveValue,
                            IsMissing: string.IsNullOrWhiteSpace(effectiveValue),
                            f.TargetTemplateSectionId);
                    })
                    .ToList();

                var warnings = new List<string>(starter.Readiness.MissingRequirements);
                if (string.IsNullOrWhiteSpace(starter.Scope))
                {
                    warnings.Add("Project scope has not been specified yet.");
                }

                var profile = starter.ExtendedProfile;
                var isSoftwareProject = ResearchDecisionGovernor.IsSoftwareEngineeringProject(starter.ProjectType,
                    profile?.TechnologyStack, profile?.SystemArchitecture, profile?.SoftwareDevelopmentMethodology,
                    profile?.FunctionalRequirementsSummary, starter.WorkspaceDiscipline);
                // A missing software solution is irrelevant to documentary, educational and other
                // non-software studies. Reuse Writer's discipline decision rather than title heuristics.
                if (isSoftwareProject && string.IsNullOrWhiteSpace(starter.ProposedSolution))
                {
                    warnings.Add("Proposed software solution has not been specified yet.");
                }

                return new ResearchStarterContextSnapshot(
                    WorkspaceId: starter.WorkspaceId,
                    ContextRevision: starter.ContextRevision,
                    StarterStatus: starter.Status,
                    ResearchDiscipline: starter.WorkspaceDiscipline.HasValue
                        ? SkiliteScholar.Domain.Workspaces.ResearchDisciplineMetadata.GetDisplayName(starter.WorkspaceDiscipline.Value)
                        : !string.IsNullOrWhiteSpace(starter.ProjectType)
                        ? starter.ProjectType.Trim()
                        : "Academic Research",
                    ProjectTitle: starter.ProjectTitle,
                    ProjectDescription: starter.ProjectDescription,
                    ProjectType: starter.ProjectType,
                    TargetUsers: starter.TargetUsers,
                    ProposedSolution: starter.ProposedSolution,
                    ProblemDescription: starter.ProblemDescription,
                    ExistingSituation: starter.ExistingSituation,
                    CurrentChallenges: starter.CurrentChallenges,
                    AffectedStakeholders: starter.AffectedStakeholders,
                    ProposedImprovement: starter.ProposedImprovement,
                    Significance: starter.Significance,
                    ResearchAim: starter.ResearchAim,
                    Objectives: starter.Objectives,
                    Questions: starter.Questions,
                    Scope: starter.Scope,
                    Limitations: starter.Limitations,
                    Assumptions: starter.Assumptions,
                    ExpectedOutcomes: starter.ExpectedOutcomes,
                    AcademicContext: academic,
                    IncludedCustomFields: includedFields,
                    WritingPreferences: starter.WritingPreferences,
                    MissingInformationWarnings: warnings,
                    GeneratedUtc: timeProvider.GetUtcNow().UtcDateTime,
                    ExtendedProfile: starter.ExtendedProfile ?? ResearchStarterExtendedProfileDto.Empty,
                    WorkspaceDiscipline: starter.WorkspaceDiscipline);
            },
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
            throw new UnauthorizedAccessException("Researcher session changed before context generation completed.");
        }

        return snapshot;
    }

    public string FormatAsReadableText(ResearchStarterContextSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var sb = new StringBuilder();
        sb.AppendLine("SKILITE SCHOLAR — LOCAL RESEARCH CONTEXT SNAPSHOT");
        sb.AppendLine($"Status: {snapshot.StarterStatus} | Context Revision: {snapshot.ContextRevision} | Discipline: {snapshot.ResearchDiscipline}");
        sb.AppendLine("Notice: Generated locally on this computer. No data has been transmitted to any AI provider.");
        sb.AppendLine();

        sb.AppendLine("== PROJECT IDENTITY ==");
        sb.AppendLine($"Topic: {snapshot.ProjectTitle}");
        AppendIfPresent(sb, "Project Type", snapshot.ProjectType);
        AppendIfPresent(sb, "Description", snapshot.ProjectDescription);
        AppendIfPresent(sb, "Target Users", snapshot.TargetUsers);
        AppendIfPresent(sb, "Proposed Solution", snapshot.ProposedSolution);
        sb.AppendLine();

        sb.AppendLine("== RESEARCH PROBLEM ==");
        AppendIfPresent(sb, "Initial Problem Notes", snapshot.ProblemDescription);
        AppendIfPresent(sb, "Existing Situation", snapshot.ExistingSituation);
        AppendIfPresent(sb, "Current Challenges", snapshot.CurrentChallenges);
        AppendIfPresent(sb, "Affected Stakeholders", snapshot.AffectedStakeholders);
        AppendIfPresent(sb, "Proposed Improvement", snapshot.ProposedImprovement);
        AppendIfPresent(sb, "Significance", snapshot.Significance);
        sb.AppendLine();

        sb.AppendLine("== AIM, OBJECTIVES & QUESTIONS ==");
        AppendIfPresent(sb, "Main Aim", snapshot.ResearchAim);
        if (snapshot.Objectives.Count > 0)
        {
            sb.AppendLine("Specific Objectives:");
            for (var i = 0; i < snapshot.Objectives.Count; i++)
            {
                var obj = snapshot.Objectives[i];
                var cat = string.IsNullOrWhiteSpace(obj.Category) ? string.Empty : $" [{obj.Category}]";
                sb.AppendLine($"  {i + 1}. {obj.Statement}{cat}");
            }
        }

        if (snapshot.Questions.Count > 0)
        {
            sb.AppendLine("Research Questions:");
            for (var i = 0; i < snapshot.Questions.Count; i++)
            {
                sb.AppendLine($"  Q{i + 1}. {snapshot.Questions[i].QuestionText}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("== SCOPE & OUTCOMES ==");
        AppendIfPresent(sb, "Scope", snapshot.Scope);
        AppendIfPresent(sb, "Limitations", snapshot.Limitations);
        AppendIfPresent(sb, "Assumptions", snapshot.Assumptions);
        AppendIfPresent(sb, "Expected Outcomes", snapshot.ExpectedOutcomes);
        sb.AppendLine();

        sb.AppendLine("== INCLUDED CUSTOM FIELDS ==");
        if (snapshot.IncludedCustomFields.Count == 0)
        {
            sb.AppendLine("  (None included)");
        }
        else
        {
            foreach (var f in snapshot.IncludedCustomFields)
            {
                sb.AppendLine($"  - {f.Name}: {(f.IsMissing ? "[Not provided]" : f.Value)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("== ACADEMIC CONTEXT (PII-FREE) ==");
        AppendIfPresent(sb, "Institution", snapshot.AcademicContext.Institution);
        AppendIfPresent(sb, "Department", snapshot.AcademicContext.Department);
        AppendIfPresent(sb, "Programme", snapshot.AcademicContext.ProgrammeOfStudy);
        AppendIfPresent(sb, "Academic Level", snapshot.AcademicContext.AcademicLevel?.ToString());
        AppendIfPresent(sb, "Academic Year", snapshot.AcademicContext.AcademicYear);
        sb.AppendLine();

        sb.AppendLine("== WRITING PREFERENCES ==");
        sb.AppendLine($"Language: {snapshot.WritingPreferences.PreferredLanguage} | Style: {snapshot.WritingPreferences.WritingStyle} | Spelling: {snapshot.WritingPreferences.SpellingConvention} | Depth: {snapshot.WritingPreferences.ExplanationDepth}");
        AppendIfPresent(sb, "Additional Instructions", snapshot.WritingPreferences.AdditionalInstructions);

        if (snapshot.MissingInformationWarnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("== MISSING INFORMATION WARNINGS ==");
            foreach (var w in snapshot.MissingInformationWarnings)
            {
                sb.AppendLine($"  ! {w}");
            }
        }

        return sb.ToString();
    }

    public string FormatAsJson(ResearchStarterContextSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, JsonOptions);
    }

    private static void AppendIfPresent(StringBuilder sb, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            sb.AppendLine($"{label}: {value}");
        }
    }

    private static bool IsUnmodifiedSuggestedPlaceholder(string fieldName, string value)
    {
        var trimmed = value.Trim();
        return SuggestedResearchFieldsCatalog.All.Any(s =>
            string.Equals(s.Name, fieldName.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(s.Description.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
    }

    private static string? FormatFieldValue(CustomFieldType type, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (type is CustomFieldType.MultipleChoice or CustomFieldType.List)
        {
            var items = CustomFieldValueValidator.ParseListItems(raw);
            return items.Count == 0 ? null : string.Join(", ", items);
        }

        if (type == CustomFieldType.Boolean)
        {
            return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) ? "Yes" : "No";
        }

        return raw;
    }
}
