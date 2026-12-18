namespace SkiliteScholar.Domain.Workspaces;

/// <summary>
/// Supported academic research discipline. Skilite Scholar Desktop Edition is exclusively for
/// software development academic projects.
/// </summary>
public enum ResearchDiscipline
{
    SoftwareDevelopment = 0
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
