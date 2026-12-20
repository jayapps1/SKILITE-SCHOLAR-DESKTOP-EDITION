namespace SkiliteScholar.Cloud.Domain;

/// <summary>
/// Server-authoritative subscription tiers. Upgrade and billing flows are implemented in Phase 6E.
/// </summary>
public enum CloudPlanTier
{
    Starter = 0,
    Companion = 1,
    Platinum = 2
}

public enum CloudAccountStatus
{
    Active = 0,
    Suspended = 1,
    Revoked = 2
}

public enum DeviceConnectionStatus
{
    Active = 0,
    Revoked = 1,
    Expired = 2
}

public enum ManagedAiOperationType
{
    TextGeneration = 0,
    WritingRefinement = 1,
    DraftPreparation = 2,
    EmbeddingGeneration = 3,
    ModelCatalog = 4,
    ConnectionTest = 5,
    AcademicWriting = 6,
    LiteratureReview = 7,
    ResearchMethodology = 8,
    DiagramDesign = 9,
    TechnicalDocumentation = 10,
    ManuscriptReview = 11
}

public enum ManagedAiRequestStatus
{
    Succeeded = 0,
    Denied = 1,
    RateLimited = 2,
    Failed = 3,
    Cancelled = 4
}

public enum UsageReservationStatus
{
    Reserved = 0,
    Reconciled = 1,
    Released = 2
}
