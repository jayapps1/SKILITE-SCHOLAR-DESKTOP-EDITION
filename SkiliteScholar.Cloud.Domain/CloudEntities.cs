namespace SkiliteScholar.Cloud.Domain;

/// <summary>
/// Verified online researcher identity derived strictly from server-validated OIDC/JWT claims.
/// Local desktop phone numbers are never treated as proof of remote account ownership.
/// </summary>
public sealed class CloudAccount
{
    public Guid Id { get; set; }
    public string IdentityIssuer { get; set; } = string.Empty;
    public string ExternalSubjectId { get; set; } = string.Empty;
    public string? NormalizedPhoneNumber { get; set; }
    public string? UnverifiedProfilePhone { get; set; }
    public bool PhoneVerified { get; set; }
    public DateTime? PhoneVerifiedUtc { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; set; }
    public string? DisplayName { get; set; }
    public DateTime? TermsAcceptedUtc { get; set; }
    public CloudPlanTier PlanTier { get; set; } = CloudPlanTier.Starter;
    public CloudAccountStatus Status { get; set; } = CloudAccountStatus.Active;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public CloudEntitlement? Entitlement { get; set; }
    public List<DesktopDeviceConnection> DeviceConnections { get; set; } = [];
    public List<ManagedAiUsageRecord> UsageRecords { get; set; } = [];
}

/// <summary>
/// Server-authoritative entitlement state for a CloudAccount.
/// Managed AI is denied by default on Starter unless explicitly granted for isolated dev/test.
/// </summary>
public sealed class CloudEntitlement
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public CloudPlanTier PlanTier { get; set; } = CloudPlanTier.Starter;
    public bool ManagedAiEnabled { get; set; }
    public string AllowedModelsCsv { get; set; } = string.Empty;
    public int DailyRequestLimit { get; set; }
    public int MaxTokensPerRequest { get; set; } = 4096;
    public bool CloudStorageEligible { get; set; }
    public int? CreditsAvailable { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public CloudAccount? CloudAccount { get; set; }

    public IReadOnlyList<string> GetAllowedModels() =>
        string.IsNullOrWhiteSpace(AllowedModelsCsv)
            ? []
            : AllowedModelsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// Represents an approved link between a desktop installation and a verified CloudAccount.
/// Only SHA-256 hashes of issued session tokens are persisted in the database.
/// </summary>
public sealed class DesktopDeviceConnection
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public string DeviceFingerprintHash { get; set; } = string.Empty;
    public string AccessTokenHash { get; set; } = string.Empty;
    public string? PublicKeySpkiBase64 { get; set; }
    public string? PublicKeyThumbprint { get; set; }
    public DateTime IssuedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? LastUsedUtc { get; set; }
    public DeviceConnectionStatus Status { get; set; } = DeviceConnectionStatus.Active;
    public DateTime? RevokedUtc { get; set; }

    public CloudAccount? CloudAccount { get; set; }
}

/// <summary>
/// Authoritative server-side record of every managed AI gateway request.
/// Prompts and generated research content are intentionally excluded for researcher privacy.
/// </summary>
public sealed class ManagedAiUsageRecord
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public Guid? DeviceConnectionId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public string UpstreamProvider { get; set; } = string.Empty;
    public string RequestedModelId { get; set; } = string.Empty;
    public string? ExecutedModelId { get; set; }
    public ManagedAiOperationType OperationType { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int EmbeddingTokens { get; set; }
    public int TotalTokens { get; set; }
    public ManagedAiRequestStatus Status { get; set; }
    public decimal? EstimatedProviderCostUsd { get; set; }
    public long DurationMs { get; set; }
    public string? ErrorCode { get; set; }
    public DateTime CreatedUtc { get; set; }

    public CloudAccount? CloudAccount { get; set; }
}

/// <summary>
/// Prepares atomic usage reservation and reconciliation for the Phase 6E credit ledger.
/// </summary>
public sealed class UsageReservation
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public int EstimatedTokens { get; set; }
    public int? ActualTokens { get; set; }
    public UsageReservationStatus Status { get; set; } = UsageReservationStatus.Reserved;
    public DateTime CreatedUtc { get; set; }
    public DateTime? ReconciledUtc { get; set; }
}
