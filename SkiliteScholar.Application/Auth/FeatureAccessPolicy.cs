namespace SkiliteScholar.Application.Auth;

public enum AppAccessState
{
    Unauthenticated = 0,
    Locked = 1,
    Guest = 2,
    Starter = 3,
    Companion = 4,
    Platinum = 5,
    ExpiredSubscription = 6
}

public enum AppFeature
{
    ManualWorkspaces = 0,
    ManualTemplates = 1,
    SourceImportAndKeywordSearch = 2,
    PersonalAiProviders = 3,
    LocalAiProviders = 4,
    AiResearchAssistant = 5,
    SemanticRagEmbeddings = 6,
    ManagedCloudAi = 7,
    PaidUpgradeCheckout = 8,
    CreditTopUpPurchase = 9
}

public sealed record FeatureAccessDecision(
    bool IsAllowed,
    AppAccessState AccessState,
    string? DenialReason = null,
    bool RequiresRegistration = false,
    bool RequiresUpgrade = false);

/// <summary>
/// Centralized feature-access authorization policy enforced at both presentation and application-service levels.
/// Guest is an access mode (never a subscription plan) that permits manual offline research while blocking all AI operations.
/// Cloud benefits remain strictly server-authorized.
/// </summary>
public interface IFeatureAccessPolicy
{
    AppAccessState ResolveCurrentState(string? knownCloudPlanTier = null, string? knownSubscriptionStatus = null);

    FeatureAccessDecision Evaluate(
        AppFeature feature,
        string? knownCloudPlanTier = null,
        string? knownSubscriptionStatus = null);

    void EnsureAllowed(
        AppFeature feature,
        string? knownCloudPlanTier = null,
        string? knownSubscriptionStatus = null);
}

public sealed class FeatureAccessPolicy(ICurrentUserContext currentUser) : IFeatureAccessPolicy
{
    public const string GuestAiRestrictionMessage = "Create your free Starter account to unlock AI-assisted research.";

    public AppAccessState ResolveCurrentState(string? knownCloudPlanTier = null, string? knownSubscriptionStatus = null)
    {
        if (!currentUser.IsAuthenticated) return AppAccessState.Unauthenticated;
        if (currentUser.IsLocked) return AppAccessState.Locked;
        if (currentUser.IsGuest) return AppAccessState.Guest;

        if (string.Equals(knownSubscriptionStatus, "Expired", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(knownSubscriptionStatus, "PastDue", StringComparison.OrdinalIgnoreCase))
        {
            return AppAccessState.ExpiredSubscription;
        }

        if (string.Equals(knownCloudPlanTier, "Platinum", StringComparison.OrdinalIgnoreCase))
        {
            return AppAccessState.Platinum;
        }

        if (string.Equals(knownCloudPlanTier, "Companion", StringComparison.OrdinalIgnoreCase))
        {
            return AppAccessState.Companion;
        }

        return AppAccessState.Starter;
    }

    public FeatureAccessDecision Evaluate(
        AppFeature feature,
        string? knownCloudPlanTier = null,
        string? knownSubscriptionStatus = null)
    {
        var state = ResolveCurrentState(knownCloudPlanTier, knownSubscriptionStatus);

        if (state == AppAccessState.Unauthenticated)
        {
            return new FeatureAccessDecision(false, state, "Sign in or continue as Guest to access Skilite Scholar.", RequiresRegistration: true);
        }

        if (state == AppAccessState.Locked)
        {
            return new FeatureAccessDecision(false, state, "Your session is locked. Unlock Skilite Scholar with your authenticator code to continue.");
        }

        // Manual offline research features are available to Guest and all registered plans (including expired subscriptions).
        if (feature is AppFeature.ManualWorkspaces or AppFeature.ManualTemplates or AppFeature.SourceImportAndKeywordSearch)
        {
            return new FeatureAccessDecision(true, state);
        }

        // Guest Mode blocks ALL AI operations, API configuration, and paid upgrades.
        if (state == AppAccessState.Guest)
        {
            return new FeatureAccessDecision(false, state, GuestAiRestrictionMessage, RequiresRegistration: true);
        }

        // Registered Starter, Companion, Platinum, and Expired subscribers always retain Personal & Local AI + AI Research Assistant + Semantic RAG + Paid Upgrade Checkout.
        if (feature is AppFeature.PersonalAiProviders or AppFeature.LocalAiProviders or AppFeature.AiResearchAssistant or AppFeature.SemanticRagEmbeddings or AppFeature.PaidUpgradeCheckout)
        {
            return new FeatureAccessDecision(true, state);
        }

        // Managed Cloud AI and Credit Top-Ups require an active Companion or Platinum server-authorized subscription.
        if (feature is AppFeature.ManagedCloudAi or AppFeature.CreditTopUpPurchase)
        {
            if (state is AppAccessState.Companion or AppAccessState.Platinum)
            {
                return new FeatureAccessDecision(true, state);
            }

            var reason = state == AppAccessState.ExpiredSubscription
                ? "Your paid subscription has expired. Renew your subscription to resume Managed Cloud AI and credit purchases; your Personal and Local AI providers remain available."
                : "Upgrade to Companion or Platinum to unlock Managed Skilite Cloud AI and add-on credit packages.";
            return new FeatureAccessDecision(false, state, reason, RequiresUpgrade: true);
        }

        return new FeatureAccessDecision(false, state, "This feature is not available in your current access mode.");
    }

    public void EnsureAllowed(
        AppFeature feature,
        string? knownCloudPlanTier = null,
        string? knownSubscriptionStatus = null)
    {
        var decision = Evaluate(feature, knownCloudPlanTier, knownSubscriptionStatus);
        if (!decision.IsAllowed)
        {
            throw new UnauthorizedAccessException(decision.DenialReason ?? GuestAiRestrictionMessage);
        }
    }
}
