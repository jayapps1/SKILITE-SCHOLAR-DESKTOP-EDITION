namespace SkiliteScholar.Application.AI;

public sealed record AiContextContributorDto(
    string Category,
    int EstimatedTokens,
    bool IsEssential,
    bool WasIncluded,
    string? OmissionReason = null);

/// <summary>
/// Redacted, researcher-understandable AI request diagnostics snapshot (Design A3 / Section 21).
/// Never contains API keys, session tokens, personal identifiers, or raw sensitive prompt text.
/// </summary>
public sealed record AiRequestDiagnosticsDto(
    string ActiveAccessMethod,
    string ProviderDisplayName,
    string ModelId,
    string RequestPurpose,
    string? TargetSectionHeading,
    int EstimatedInputTokens,
    int ReservedOutputTokens,
    int EffectiveInputBudget,
    int? ModelContextWindowTokens,
    IReadOnlyList<string> IncludedCategories,
    IReadOnlyList<string> OmittedCategories,
    IReadOnlyList<string> ExclusionReasons,
    IReadOnlyList<AiContextContributorDto> TopContributors,
    string Status,
    string? ActionableRecoveryGuidance,
    int? ActualInputTokens,
    int? ActualOutputTokens,
    DateTime CapturedUtc);

/// <summary>
/// Computes model-aware effective input token budgets and actionable oversized-request diagnostics (AI-07).
/// Preserves strict explicit caller budgets while preventing high-context models (e.g., Gemini 1M, GPT-4o 128K)
/// from being artificially blocked by legacy 6,000-7,000 token defaults.
/// </summary>
public static class AiContextBudgetCalculator
{
    public const int DefaultProtocolOverheadTokens = 512;
    public const int SafeAutomaticInputCapTokens = 64_000;

    /// <summary>
    /// Computes the effective input token budget for a generation request.
    /// If the caller explicitly supplied a tighter budget than <paramref name="defaultContractBudget"/>,
    /// that tighter budget is strictly enforced. Otherwise, if the selected model reports a verified
    /// larger context window, the budget expands safely up to <see cref="SafeAutomaticInputCapTokens"/>
    /// after reserving <paramref name="reservedOutputTokens"/> and <paramref name="protocolOverheadTokens"/>.
    /// </summary>
    public static int ComputeEffectiveInputBudget(
        int requestedBudget,
        int defaultContractBudget,
        int? modelContextWindowTokens,
        int reservedOutputTokens,
        int protocolOverheadTokens = DefaultProtocolOverheadTokens)
    {
        if (requestedBudget <= 0) return 0;

        // Always honor an explicit caller budget that is strictly tighter than the contract default.
        if (requestedBudget < defaultContractBudget)
        {
            return requestedBudget;
        }

        if (modelContextWindowTokens is not > 0)
        {
            return requestedBudget;
        }

        var availableAfterReserve = modelContextWindowTokens.Value - Math.Max(0, reservedOutputTokens) - Math.Max(0, protocolOverheadTokens);
        if (availableAfterReserve <= 0)
        {
            return requestedBudget;
        }

        var boundedModelBudget = Math.Min(SafeAutomaticInputCapTokens, availableAfterReserve);
        return Math.Max(requestedBudget, boundedModelBudget);
    }

    public static int EstimateTokens(string? systemPrompt, string? userPrompt)
    {
        var totalChars = (systemPrompt?.Length ?? 0) + (userPrompt?.Length ?? 0);
        return totalChars <= 0 ? 0 : (int)Math.Ceiling(totalChars / 4.0);
    }

    public static string BuildOversizedBudgetMessage(
        int estimatedInputTokens,
        int effectiveBudget,
        int reservedOutputTokens,
        string? modelId,
        IReadOnlyList<AiContextContributorDto>? contributors = null)
    {
        var modelPart = string.IsNullOrWhiteSpace(modelId) ? "the selected model" : $"\"{modelId}\"";
        var topPart = string.Empty;
        if (contributors is { Count: > 0 })
        {
            var top = contributors
                .OrderByDescending(c => c.EstimatedTokens)
                .Take(3)
                .Select(c => $"{c.Category} (~{c.EstimatedTokens:N0} tok)");
            topPart = $" Largest contributors: {string.Join(", ", top)}.";
        }

        return $"The required context (~{estimatedInputTokens:N0} estimated input tokens) exceeds the effective input budget of {effectiveBudget:N0} tokens for {modelPart} (with {reservedOutputTokens:N0} tokens reserved for output).{topPart} " +
               "Your current draft was preserved and no generation request was sent. Narrow selected sources or optional context, lower the target output length, or choose a configured model with a larger context window.";
    }
}
