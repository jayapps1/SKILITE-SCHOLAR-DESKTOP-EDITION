using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Domain.ResearchStarter;

public sealed record ResearchStarterReadiness(bool IsReady, IReadOnlyList<string> MissingRequirements);

/// <summary>
/// Structured software development project brief for a single workspace (at most one per workspace).
/// Forms the authoritative project context for future templates, RAG, writing and diagramming.
/// </summary>
public class ResearchStarter
{
    public const int MinSubstantiveLength = 10;

    public Guid Id { get; set; }

    public Guid WorkspaceId { get; set; }

    // Step 1: Project Information
    public string ProjectTitle { get; set; } = string.Empty;

    public string? ProjectDescription { get; set; }

    public string? ProjectType { get; set; }

    public string? TargetUsers { get; set; }

    public string? ProposedSolution { get; set; }

    // Step 2: Research Problem (raw researcher notes, distinct from polished academic statement)
    public string? ProblemDescription { get; set; }

    public string? ExistingSituation { get; set; }

    public string? CurrentChallenges { get; set; }

    public string? AffectedStakeholders { get; set; }

    public string? ProposedImprovement { get; set; }

    public string? Significance { get; set; }

    // Step 3: Aim
    public string? ResearchAim { get; set; }

    // Step 4: Scope & Expected Outcomes
    public string? Scope { get; set; }

    public string? Limitations { get; set; }

    public string? Delimitations { get; set; }

    public string? Assumptions { get; set; }

    public string? ExpectedOutcomes { get; set; }

    // Expanded Structured Research & Software Engineering Context (nullable additive columns)
    public string? BackgroundOfStudy { get; set; }

    public string? StudyArea { get; set; }

    public string? TargetPopulation { get; set; }

    public string? ResearchMethodology { get; set; }

    public string? DataCollectionMethods { get; set; }

    public string? SoftwareDevelopmentMethodology { get; set; }

    public string? TechnologyStack { get; set; }

    public string? SystemArchitecture { get; set; }

    public string? FunctionalRequirementsSummary { get; set; }

    public string? NonFunctionalRequirementsSummary { get; set; }

    public ProjectImplementationStatus ImplementationStatus { get; set; } = ProjectImplementationStatus.Proposed;

    public string? ImplementationEvaluationNotes { get; set; }

    // Optional project-specific academic overrides (falls back to ResearcherProfile when null)
    public string? ProjectInstitution { get; set; }

    public string? ProjectDepartment { get; set; }

    public string? ProjectProgramme { get; set; }

    public string? ProjectAcademicLevel { get; set; }

    public string? PreferredCitationStyle { get; set; }

    // Lifecycle, draft resumption & optimistic concurrency
    public int LastCompletedStep { get; set; } = 1;

    public ResearchStarterStatus Status { get; set; } = ResearchStarterStatus.Draft;

    public int ContextRevision { get; set; } = 1;

    public int ConcurrencyVersion { get; set; } = 1;

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public ResearchWritingPreferences WritingPreferences { get; set; } = ResearchWritingPreferences.CreateDefault();

    public Workspace? Workspace { get; set; }

    public ICollection<ResearchObjective> Objectives { get; set; } = [];

    public ICollection<ResearchQuestion> Questions { get; set; } = [];

    public ICollection<ResearchCustomField> CustomFields { get; set; } = [];

    public static ResearchStarter SeedFromWorkspace(Workspace workspace, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return new ResearchStarter
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspace.Id,
            ProjectTitle = workspace.Title,
            ProjectDescription = workspace.ShortDescription,
            Status = ResearchStarterStatus.Draft,
            LastCompletedStep = 1,
            ContextRevision = 1,
            ConcurrencyVersion = 1,
            WritingPreferences = ResearchWritingPreferences.CreateDefault(),
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };
    }

    /// <summary>
    /// Evaluates whether the required core project brief has been supplied to mark the starter Ready.
    /// Optional fields and academic profile details are not required.
    /// </summary>
    public ResearchStarterReadiness EvaluateReadiness()
    {
        var missing = new List<string>();

        if (string.IsNullOrWhiteSpace(ProjectTitle) || ProjectTitle.Trim().Length < Workspace.MinTitleLength)
        {
            missing.Add($"Research topic / project title (at least {Workspace.MinTitleLength} characters).");
        }

        if (string.IsNullOrWhiteSpace(ProjectDescription) || ProjectDescription.Trim().Length < MinSubstantiveLength)
        {
            missing.Add($"Project description (at least {MinSubstantiveLength} characters).");
        }

        if (string.IsNullOrWhiteSpace(ProblemDescription) || ProblemDescription.Trim().Length < MinSubstantiveLength)
        {
            missing.Add($"Initial problem description (at least {MinSubstantiveLength} characters).");
        }

        if (string.IsNullOrWhiteSpace(ResearchAim) || ResearchAim.Trim().Length < MinSubstantiveLength)
        {
            missing.Add($"Main research aim (at least {MinSubstantiveLength} characters).");
        }

        var validObjectives = Objectives.Count(o => !string.IsNullOrWhiteSpace(o.Statement));
        if (validObjectives == 0)
        {
            missing.Add("At least one specific research objective.");
        }

        foreach (var field in CustomFields.Where(f => f.Status == CustomFieldStatus.Active && f.IsRequired).OrderBy(f => f.DisplayOrder))
        {
            var options = field.Options.OrderBy(o => o.DisplayOrder).Select(o => o.Label).ToList();
            var check = CustomFieldValueValidator.ValidateAndNormalize(field.FieldType, field.SerializedValue, isRequired: true, options);
            if (!check.IsValid)
            {
                missing.Add($"Required custom field \"{field.Name}\": {check.ErrorMessage}");
            }
        }

        return new ResearchStarterReadiness(missing.Count == 0, missing);
    }
}
