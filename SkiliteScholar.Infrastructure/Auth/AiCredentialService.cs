using System.Text;
using SkiliteScholar.Application.Auth;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// Ownership-enforced per-researcher AI API credential storage foundation for Phase 6.
/// Rejects any cross-researcher access attempt and never logs or persists plaintext API keys.
/// </summary>
public sealed class AiCredentialService(
    ICurrentUserContext currentUser,
    ISecureCredentialStore credentialStore) : IAiCredentialService
{
    public async Task SaveProviderApiKeyAsync(Guid researcherId, string providerId, string apiKey, CancellationToken cancellationToken = default)
    {
        EnsureAuthorizedOwner(researcherId);
        var key = BuildKey(providerId);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("API key must not be empty.", nameof(apiKey));
        }

        var bytes = Encoding.UTF8.GetBytes(apiKey.Trim());
        try
        {
            await credentialStore.SaveSecretAsync(researcherId, key, bytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Array.Clear(bytes);
        }
    }

    public Task<bool> HasProviderApiKeyAsync(Guid researcherId, string providerId, CancellationToken cancellationToken = default)
    {
        EnsureAuthorizedOwner(researcherId);
        return credentialStore.ExistsAsync(researcherId, BuildKey(providerId), cancellationToken);
    }

    public async Task<string?> GetProviderApiKeyAsync(Guid researcherId, string providerId, CancellationToken cancellationToken = default)
    {
        EnsureAuthorizedOwner(researcherId);
        var bytes = await credentialStore.TryReadSecretAsync(researcherId, BuildKey(providerId), cancellationToken).ConfigureAwait(false);
        if (bytes is null)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            Array.Clear(bytes);
        }
    }

    public Task DeleteProviderApiKeyAsync(Guid researcherId, string providerId, CancellationToken cancellationToken = default)
    {
        EnsureAuthorizedOwner(researcherId);
        return credentialStore.DeleteSecretAsync(researcherId, BuildKey(providerId), cancellationToken);
    }

    private void EnsureAuthorizedOwner(Guid researcherId)
    {
        if (currentUser.IsGuest || researcherId == GuestIdentity.GuestOwnerId)
        {
            throw new UnauthorizedAccessException(FeatureAccessPolicy.GuestAiRestrictionMessage);
        }

        if (researcherId == Guid.Empty)
        {
            throw new ArgumentException("Researcher ID must not be empty.", nameof(researcherId));
        }

        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != researcherId)
        {
            throw new UnauthorizedAccessException("Access to another researcher's credentials is not permitted.");
        }
    }

    private static string BuildKey(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            throw new ArgumentException("AI provider identifier is required.", nameof(providerId));
        }

        return $"ai-provider-{providerId.Trim().ToLowerInvariant()}";
    }
}
