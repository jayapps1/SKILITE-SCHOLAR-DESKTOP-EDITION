using SkiliteScholar.Domain.Auth;

namespace SkiliteScholar.Application.Auth;

public sealed record ResearcherProfileDto(
    Guid ResearcherId,
    string NormalizedPhoneNumber,
    string? FullName,
    string? Email,
    string? AvatarFilePath,
    string? Institution,
    string? Faculty,
    string? Department,
    string? ProgrammeOfStudy,
    AcademicLevel? AcademicLevel,
    string? StudentIndexNumber,
    string? AcademicYear,
    string? Semester,
    string? SupervisorName,
    string? ResearchInterests,
    bool ProfilePromptDismissed,
    int CompletionPercent);

public sealed record UpdateProfileRequest(
    string? FullName,
    string? Email,
    string? Institution,
    string? Faculty,
    string? Department,
    string? ProgrammeOfStudy,
    AcademicLevel? AcademicLevel,
    string? StudentIndexNumber,
    string? AcademicYear,
    string? Semester,
    string? SupervisorName,
    string? ResearchInterests);

public sealed record AvatarUploadResult(bool Succeeded, string? AvatarFilePath, string? ErrorMessage);

/// <summary>
/// Non-PII academic context safe for future Research Starter, Research Context Engine and AI prompts.
/// Explicitly excludes phone number, email address, student index number and credentials.
/// </summary>
public sealed record AcademicContextSnapshot(
    string? Institution,
    string? Faculty,
    string? Department,
    string? ProgrammeOfStudy,
    AcademicLevel? AcademicLevel,
    string? AcademicYear,
    string? Semester,
    string? SupervisorName,
    string? ResearchInterests);

public interface IUserProfileService
{
    Task<ResearcherProfileDto> GetCurrentProfileAsync(CancellationToken cancellationToken = default);

    Task<ResearcherProfileDto> UpdateCurrentProfileAsync(UpdateProfileRequest request, CancellationToken cancellationToken = default);

    Task<AvatarUploadResult> UploadAvatarAsync(string sourceFilePath, CancellationToken cancellationToken = default);

    Task RemoveAvatarAsync(CancellationToken cancellationToken = default);

    Task DismissProfilePromptAsync(CancellationToken cancellationToken = default);

    Task<AcademicContextSnapshot> GetAcademicContextForResearchAsync(CancellationToken cancellationToken = default);
}
