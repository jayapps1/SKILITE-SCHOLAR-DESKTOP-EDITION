using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// Manages the authenticated researcher's personal and academic profile, including safe avatar upload
/// validation and PII-free academic context extraction for future research/AI modules.
/// </summary>
public sealed class UserProfileService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IApplicationPaths paths,
    TimeProvider timeProvider,
    IMemoryCacheService? memoryCache = null) : IUserProfileService
{
    public const long MaxAvatarBytes = 2 * 1024 * 1024; // 2 MB

    public async Task<ResearcherProfileDto> GetCurrentProfileAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = RequireAuthorizedResearcherId();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var account = await context.ResearcherAccounts
            .Include(a => a.Profile)
            .SingleAsync(a => a.Id == researcherId, cancellationToken)
            .ConfigureAwait(false);

        var profile = account.Profile ?? CreateMissingProfile(context, researcherId);
        if (account.Profile is null)
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return ToDto(account.NormalizedPhoneNumber, profile);
    }

    public async Task<ResearcherProfileDto> UpdateCurrentProfileAsync(UpdateProfileRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var researcherId = RequireAuthorizedResearcherId();

        if (!string.IsNullOrWhiteSpace(request.Email) && !request.Email.Contains('@'))
        {
            throw new ArgumentException("Please enter a valid email address or leave it blank.", nameof(request));
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var account = await context.ResearcherAccounts
            .Include(a => a.Profile)
            .SingleAsync(a => a.Id == researcherId, cancellationToken)
            .ConfigureAwait(false);

        var profile = account.Profile ?? CreateMissingProfile(context, researcherId);

        profile.FullName = Clean(request.FullName, 150);
        profile.Email = Clean(request.Email, 200);
        profile.Institution = Clean(request.Institution, 200);
        profile.Faculty = Clean(request.Faculty, 150);
        profile.Department = Clean(request.Department, 150);
        profile.ProgrammeOfStudy = Clean(request.ProgrammeOfStudy, 180);
        profile.AcademicLevel = request.AcademicLevel;
        profile.StudentIndexNumber = Clean(request.StudentIndexNumber, 64);
        profile.AcademicYear = Clean(request.AcademicYear, 32);
        profile.Semester = Clean(request.Semester, 32);
        profile.SupervisorName = Clean(request.SupervisorName, 150);
        profile.ResearchInterests = Clean(request.ResearchInterests, 1000);
        profile.UpdatedUtc = utcNow;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Invalidate researcher-scoped cached context snapshots when academic profile details change.
        memoryCache?.InvalidateResearcher(researcherId);

        var dto = ToDto(account.NormalizedPhoneNumber, profile);
        currentUser.UpdateProfileSummary(
            profile.GetDisplayName(account.NormalizedPhoneNumber),
            profile.GetInitials(account.NormalizedPhoneNumber),
            dto.AvatarFilePath);

        return dto;
    }

    public async Task<AvatarUploadResult> UploadAvatarAsync(string sourceFilePath, CancellationToken cancellationToken = default)
    {
        var researcherId = RequireAuthorizedResearcherId();
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            return new AvatarUploadResult(false, null, "The selected image file could not be found.");
        }

        var info = new FileInfo(sourceFilePath);
        if (info.Length == 0 || info.Length > MaxAvatarBytes)
        {
            return new AvatarUploadResult(false, null, "Profile picture must be a valid image under 2 MB.");
        }

        var bytes = await File.ReadAllBytesAsync(sourceFilePath, cancellationToken).ConfigureAwait(false);
        var detectedExtension = DetectImageExtensionByMagicBytes(bytes);
        if (detectedExtension is null)
        {
            return new AvatarUploadResult(false, null, "Only PNG, JPEG and WebP images are supported for profile pictures.");
        }

        var avatarDir = paths.GetResearcherAvatarDirectory(researcherId);
        Directory.CreateDirectory(avatarDir);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.ProfilesDirectory, avatarDir);

        var fileName = $"avatar-{Guid.NewGuid():N}{detectedExtension}";
        var targetPath = Path.Combine(avatarDir, fileName);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.ProfilesDirectory, targetPath);

        await File.WriteAllBytesAsync(targetPath, bytes, cancellationToken).ConfigureAwait(false);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var account = await context.ResearcherAccounts
            .Include(a => a.Profile)
            .SingleAsync(a => a.Id == researcherId, cancellationToken)
            .ConfigureAwait(false);

        var profile = account.Profile ?? CreateMissingProfile(context, researcherId);
        var oldFileName = profile.AvatarFileName;
        profile.AvatarFileName = fileName;
        profile.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Clean up previous avatar file if present.
        if (!string.IsNullOrWhiteSpace(oldFileName) && oldFileName != fileName)
        {
            var oldPath = Path.Combine(avatarDir, oldFileName);
            if (File.Exists(oldPath))
            {
                try { File.Delete(oldPath); } catch (IOException) { }
            }
        }

        currentUser.UpdateProfileSummary(
            profile.GetDisplayName(account.NormalizedPhoneNumber),
            profile.GetInitials(account.NormalizedPhoneNumber),
            targetPath);

        return new AvatarUploadResult(true, targetPath, null);
    }

    public async Task RemoveAvatarAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = RequireAuthorizedResearcherId();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var account = await context.ResearcherAccounts
            .Include(a => a.Profile)
            .SingleAsync(a => a.Id == researcherId, cancellationToken)
            .ConfigureAwait(false);

        if (account.Profile is null)
        {
            return;
        }

        var oldFileName = account.Profile.AvatarFileName;
        account.Profile.AvatarFileName = null;
        account.Profile.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(oldFileName))
        {
            var oldPath = Path.Combine(paths.GetResearcherAvatarDirectory(researcherId), oldFileName);
            if (File.Exists(oldPath))
            {
                try { File.Delete(oldPath); } catch (IOException) { }
            }
        }

        currentUser.UpdateProfileSummary(
            account.Profile.GetDisplayName(account.NormalizedPhoneNumber),
            account.Profile.GetInitials(account.NormalizedPhoneNumber),
            null);
    }

    public async Task DismissProfilePromptAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = RequireAuthorizedResearcherId();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var profile = await context.ResearcherProfiles
            .SingleOrDefaultAsync(p => p.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);

        if (profile is null)
        {
            return;
        }

        profile.ProfilePromptDismissed = true;
        profile.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<AcademicContextSnapshot> GetAcademicContextForResearchAsync(CancellationToken cancellationToken = default)
    {
        var profile = await GetCurrentProfileAsync(cancellationToken).ConfigureAwait(false);

        // Intentionally excludes phone number, email, student index number and credentials.
        return new AcademicContextSnapshot(
            profile.Institution,
            profile.Faculty,
            profile.Department,
            profile.ProgrammeOfStudy,
            profile.AcademicLevel,
            profile.AcademicYear,
            profile.Semester,
            profile.SupervisorName,
            profile.ResearchInterests);
    }

    private Guid RequireAuthorizedResearcherId()
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        return currentUser.ResearcherId.Value;
    }

    private ResearcherProfile CreateMissingProfile(ScholarDbContext context, Guid researcherId)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var profile = new ResearcherProfile
        {
            ResearcherId = researcherId,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };
        context.ResearcherProfiles.Add(profile);
        return profile;
    }

    private ResearcherProfileDto ToDto(string normalizedPhone, ResearcherProfile profile)
    {
        string? avatarPath = null;
        if (!string.IsNullOrWhiteSpace(profile.AvatarFileName))
        {
            var candidate = Path.Combine(paths.GetResearcherAvatarDirectory(profile.ResearcherId), profile.AvatarFileName);
            if (File.Exists(candidate))
            {
                avatarPath = candidate;
            }
        }

        return new ResearcherProfileDto(
            profile.ResearcherId,
            normalizedPhone,
            profile.FullName,
            profile.Email,
            avatarPath,
            profile.Institution,
            profile.Faculty,
            profile.Department,
            profile.ProgrammeOfStudy,
            profile.AcademicLevel,
            profile.StudentIndexNumber,
            profile.AcademicYear,
            profile.Semester,
            profile.SupervisorName,
            profile.ResearchInterests,
            profile.ProfilePromptDismissed,
            profile.CalculateCompletionPercent());
    }

    private static string? Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    private static string? DetectImageExtensionByMagicBytes(byte[] bytes)
    {
        if (bytes.Length >= 8
            && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return ".png";
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return ".jpg";
        }

        if (bytes.Length >= 12
            && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46
            && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return ".webp";
        }

        return null;
    }
}
