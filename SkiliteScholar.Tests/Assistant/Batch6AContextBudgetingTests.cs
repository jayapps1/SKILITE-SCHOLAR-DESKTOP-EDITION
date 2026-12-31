using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Infrastructure.Assistant;

namespace SkiliteScholar.Tests.Assistant;

/// <summary>
/// Batch 6A.3 tests verifying model-aware effective context budget calculation (AI-07),
/// duplicate passage/evidence removal, essential vs optional context prioritization,
/// strict preservation of explicit caller caps, and actionable oversized-request diagnostics.
/// </summary>
public sealed class Batch6AContextBudgetingTests
{
    [Fact]
    public void Batch6A_EffectiveBudget_ExpandsSafelyForHighContextModels_WhileHonoringExplicitTighterCaps()
    {
        // High-context model (Gemini 2.5 Flash 1M) using default contract budget (7000) expands safely up to 64K cap.
        var geminiBudget = AiContextBudgetCalculator.ComputeEffectiveInputBudget(
            requestedBudget: 7000, defaultContractBudget: 7000, modelContextWindowTokens: 1_000_000, reservedOutputTokens: 4096);
        Assert.Equal(AiContextBudgetCalculator.SafeAutomaticInputCapTokens, geminiBudget);

        // Smaller model (16K context) reserves output + protocol overhead accurately.
        var smallModelBudget = AiContextBudgetCalculator.ComputeEffectiveInputBudget(
            requestedBudget: 7000, defaultContractBudget: 7000, modelContextWindowTokens: 16_384, reservedOutputTokens: 2048);
        Assert.Equal(16_384 - 2048 - AiContextBudgetCalculator.DefaultProtocolOverheadTokens, smallModelBudget);

        // Explicit tighter caller cap (e.g., 1200 < 7000 default) is strictly respected.
        var strictCap = AiContextBudgetCalculator.ComputeEffectiveInputBudget(
            requestedBudget: 1200, defaultContractBudget: 7000, modelContextWindowTokens: 1_000_000, reservedOutputTokens: 2048);
        Assert.Equal(1200, strictCap);
    }

    [Fact]
    public void Batch6A_ContextBudgetService_DeduplicatesRepeatedAcademicAndProjectEvidence_BeforeTrimming()
    {
        var svc = new ContextBudgetService();
        var wsId = Guid.NewGuid();
        var repeatedPassage = "Empirical study of automated attendance verification in Ghanaian tertiary institutions.";

        var academic = new List<EvidenceReferenceDto>
        {
            new(Guid.NewGuid(), wsId, Guid.NewGuid(), Guid.NewGuid(), "Mensah (2024)", ["Mensah, A."], 2024, "10.1000/synthetic", 12, "p. 12", "Introduction", repeatedPassage, 0.92, 0.92, "Semantic", "Mensah (2024)", null),
            new(Guid.NewGuid(), wsId, Guid.NewGuid(), Guid.NewGuid(), "Mensah (2024)", ["Mensah, A."], 2024, "10.1000/synthetic", 12, "p. 12", "Introduction", "  " + repeatedPassage + "  ", 0.91, 0.91, "Lexical", "Mensah (2024)", null),
            new(Guid.NewGuid(), wsId, Guid.NewGuid(), Guid.NewGuid(), "Boateng (2025)", ["Boateng, K."], 2025, "10.1000/synthetic2", 4, "p. 4", "Results", "Distinct qualitative finding on biometric adoption.", 0.88, 0.88, "Semantic", "Boateng (2025)", null)
        };

        var peId = Guid.NewGuid();
        var project = new List<RagProjectEvidenceRecord>
        {
            new(wsId, peId, "System Architecture", default(ProjectEvidenceCategory), "Three-tier WPF + SQLite", "arch.png", "Diagram summary", null, null, false),
            new(wsId, peId, "System Architecture", default(ProjectEvidenceCategory), "Three-tier WPF + SQLite", "arch.png", "Diagram summary", null, null, false)
        };

        var (keptAcademic, keptProject, _, _, trimmed, excluded) = svc.ApplyBudget(
            maxInputTokens: 4000,
            reservedCoreTokens: 500,
            academicEvidence: academic,
            projectEvidence: project,
            history: []);

        Assert.True(trimmed);
        Assert.Equal(2, keptAcademic.Count);
        Assert.Single(keptProject);
        Assert.Contains(excluded, note => note.Contains("duplicate academic passage", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(excluded, note => note.Contains("duplicate project evidence", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Batch6A_OversizedBudgetMessage_ReportsEstimatedTokensBudgetOutputReserveAndContributors()
    {
        var contributors = new List<AiContextContributorDto>
        {
            new("System & academic policy", 1200, true, true),
            new("Academic source passages", 9500, false, true),
            new("Related previous writing", 3100, false, false, "Trimmed")
        };

        var msg = AiContextBudgetCalculator.BuildOversizedBudgetMessage(
            estimatedInputTokens: 13_800,
            effectiveBudget: 8_192,
            reservedOutputTokens: 2_048,
            modelId: "deepseek-chat",
            contributors: contributors);

        Assert.Contains("13,800", msg);
        Assert.Contains("8,192", msg);
        Assert.Contains("2,048", msg);
        Assert.Contains("deepseek-chat", msg);
        Assert.Contains("Academic source passages", msg);
        Assert.Contains("no generation request was sent", msg);
    }
}
