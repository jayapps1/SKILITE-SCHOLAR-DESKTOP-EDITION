namespace SkiliteScholar.Domain.Workspaces;

/// <summary>
/// Academic discipline, independent of document purpose, methodology and AI interaction mode.
/// Value zero and its persisted name preserve existing software workspaces without reclassification.
/// </summary>
public enum ResearchDiscipline
{
    SoftwareDevelopment = 0,
    GeneralAcademicResearch = 1,
    Education = 2,
    Agriculture = 3,
    Business = 4,
    Engineering = 5,
    SocialSciences = 6,
    ComputerScience = 7,
    HealthSciences = 8,
    Humanities = 9,
    NaturalSciences = 10,
    Other = 11
}

public static class ResearchDisciplineMetadata
{
    public static string GetDisplayName(ResearchDiscipline discipline) => discipline switch
    {
        ResearchDiscipline.SoftwareDevelopment => "Software development",
        ResearchDiscipline.GeneralAcademicResearch => "General academic research",
        ResearchDiscipline.SocialSciences => "Social sciences",
        ResearchDiscipline.ComputerScience => "Computer science",
        ResearchDiscipline.HealthSciences => "Health sciences",
        ResearchDiscipline.NaturalSciences => "Natural sciences",
        _ => discipline.ToString()
    };
}

public enum ResearchMode
{
    Manual = 0,
    AiAssisted = 1,
    Hybrid = 2
}

public enum WorkspaceStatus
{
    Active = 0,
    Archived = 1
}

/// <summary>
/// Explicit academic document purpose for a research workspace.
/// Kept distinct from ResearchMode, ResearchDiscipline, and TemplateOrigin.
/// Default value (0) preserves existing Final-Year Project Report workspaces without silent restructuring.
/// </summary>
public enum ResearchDocumentType
{
    FinalYearProjectReport = 0,
    ProjectProposal = 1,
    ResearchProposal = 2,
    ResearchReport = 3,
    Thesis = 4,
    Dissertation = 5,
    CourseworkReport = 6,
    TechnicalReport = 7,
    CustomDocument = 8
}

public static class ResearchDocumentTypeMetadata
{
    public static string GetDisplayName(ResearchDocumentType type) => type switch
    {
        ResearchDocumentType.ProjectProposal => "Project Proposal",
        ResearchDocumentType.ResearchProposal => "Research Proposal",
        ResearchDocumentType.FinalYearProjectReport => "Final-Year Project Report",
        ResearchDocumentType.ResearchReport => "Research Report",
        ResearchDocumentType.Thesis => "Thesis",
        ResearchDocumentType.Dissertation => "Dissertation",
        ResearchDocumentType.CourseworkReport => "Coursework Report",
        ResearchDocumentType.TechnicalReport => "Technical Report",
        ResearchDocumentType.CustomDocument => "Custom Document",
        _ => "Final-Year Project Report"
    };

    public static string GetShortDescription(ResearchDocumentType type) => type switch
    {
        ResearchDocumentType.ProjectProposal => "Proposed study or solution, planned methodology, expected outcomes, work plan, and budget.",
        ResearchDocumentType.ResearchProposal => "Planned research problem, literature synthesis, proposed methodology, ethics, and schedule.",
        ResearchDocumentType.FinalYearProjectReport => "Final-year academic project report covering research methods, project work, evaluation, and findings.",
        ResearchDocumentType.ResearchReport => "Structured empirical or engineering research report with methodology, results, and discussion.",
        ResearchDocumentType.Thesis => "Graduate-level thesis with rigorous literature review, theoretical framework, and empirical evaluation.",
        ResearchDocumentType.Dissertation => "Doctoral/extended dissertation with original research contribution, validation, and implications.",
        ResearchDocumentType.CourseworkReport => "Focused academic coursework or lab assignment report with requirements, design, and evaluation.",
        ResearchDocumentType.TechnicalReport => "Engineering technical report emphasizing architecture, specifications, benchmarks, and operational trade-offs.",
        ResearchDocumentType.CustomDocument => "Flexible structure driven entirely by your uploaded institutional or manually authored template.",
        _ => "Software development academic research report."
    };

    public static bool IsProposal(ResearchDocumentType type) =>
        type is ResearchDocumentType.ProjectProposal or ResearchDocumentType.ResearchProposal;

    public static string GetAiWritingDirective(ResearchDocumentType type, bool isSoftwareProject = true) => IsProposal(type)
        ? $"DOCUMENT PURPOSE: {GetDisplayName(type)} (PLANNED RESEARCH / PROPOSAL). " +
          "Write in prospective/planned framing (e.g., 'will investigate', 'is proposed to', 'expected outcomes'). " +
          (isSoftwareProject
              ? "Focus on problem motivation, proposed architecture/solution, planned methodology, expected deliverables, work plan, and resource/budget justification. "
              : "Focus on problem motivation, theoretical/conceptual framing, planned research methodology, data collection and analysis strategy, ethical considerations, work plan, and expected contributions. ") +
          "CRITICAL: NEVER fabricate completed implementation details, fake test metrics, invented evaluation results, or completed empirical findings."
        : $"DOCUMENT PURPOSE: {GetDisplayName(type)} (COMPLETED / EVIDENCE-BASED ACADEMIC DOCUMENT). " +
          (isSoftwareProject
              ? "Ground all claims about implementation, architecture, testing, and evaluation strictly in confirmed workspace facts and project evidence. "
              : "Ground all claims about research methodology, empirical data collection, analysis, findings, and evaluation strictly in confirmed workspace facts and verified research evidence. ") +
          "If empirical, implementation, or evaluation evidence is not yet present in the workspace, state honestly that the activity is planned or in progress rather than fabricating completed results or citations.";
}
