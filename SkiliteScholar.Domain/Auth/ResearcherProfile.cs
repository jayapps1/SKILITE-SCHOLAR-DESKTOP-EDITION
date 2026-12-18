namespace SkiliteScholar.Domain.Auth;

/// <summary>
/// Optional personal and academic profile details for a local researcher.
/// </summary>
public class ResearcherProfile
{
    public Guid ResearcherId { get; set; }

    public string? FullName { get; set; }

    public string? Email { get; set; }

    /// <summary>File name inside the researcher's isolated Avatar directory.</summary>
    public string? AvatarFileName { get; set; }

    public string? Institution { get; set; }

    public string? Faculty { get; set; }

    public string? Department { get; set; }

    public string? ProgrammeOfStudy { get; set; }

    public AcademicLevel? AcademicLevel { get; set; }

    public string? StudentIndexNumber { get; set; }

    public string? AcademicYear { get; set; }

    public string? Semester { get; set; }

    public string? SupervisorName { get; set; }

    public string? ResearchInterests { get; set; }

    public bool ProfilePromptDismissed { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public ResearcherAccount? Account { get; set; }

    public string GetDisplayName(string fallbackIdentifier) =>
        string.IsNullOrWhiteSpace(FullName) ? fallbackIdentifier : FullName.Trim();

    public string GetInitials(string fallbackIdentifier)
    {
        if (!string.IsNullOrWhiteSpace(FullName))
        {
            var parts = FullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
            }

            if (parts.Length == 1 && parts[0].Length > 0)
            {
                return char.ToUpperInvariant(parts[0][0]).ToString();
            }
        }

        return "RS";
    }

    public int CalculateCompletionPercent()
    {
        var checks = new[]
        {
            !string.IsNullOrWhiteSpace(FullName),
            !string.IsNullOrWhiteSpace(Institution),
            !string.IsNullOrWhiteSpace(Faculty),
            !string.IsNullOrWhiteSpace(Department),
            !string.IsNullOrWhiteSpace(ProgrammeOfStudy),
            AcademicLevel.HasValue,
            !string.IsNullOrWhiteSpace(AcademicYear),
            !string.IsNullOrWhiteSpace(SupervisorName),
            !string.IsNullOrWhiteSpace(ResearchInterests)
        };

        var filled = checks.Count(c => c);
        return (int)Math.Round(filled * 100.0 / checks.Length);
    }
}
