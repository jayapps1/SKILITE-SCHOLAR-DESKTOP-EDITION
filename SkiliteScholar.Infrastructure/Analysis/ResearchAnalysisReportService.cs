using System.Text;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Infrastructure.Analysis;

/// <summary>
/// Connects deterministic Research Analysis results with optional AI academic interpretation
/// and existing Research Writer report sections (respecting the active institutional template
/// without hardcoding Chapter 4 or overwriting existing manuscript text).
/// </summary>
public sealed class ResearchAnalysisReportService(
    IAiGenerationService aiGeneration,
    ICurrentUserContext currentUser,
    IResearchDocumentService documentService,
    IStatisticalChartRenderer chartRenderer,
    ILogger<ResearchAnalysisReportService> logger) : IResearchAnalysisReportService
{
    public async Task<(bool Succeeded, string Content, string? ModelUsed, string? ErrorMessage)> GenerateAcademicInterpretationAsync(
        Guid workspaceId,
        StatisticalAnalysisResultDto result,
        string interpretationMode,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || !currentUser.ResearcherId.HasValue)
        {
            return (false, string.Empty, null, "Sign in to your Starter or paid account to use optional AI academic interpretation. Deterministic statistical results remain available offline.");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"You are an academic research methodologist assisting with: {interpretationMode}.");
        sb.AppendLine("STRICT RULES:");
        sb.AppendLine("1. Use ONLY the exact computed statistical values supplied below. Never invent or alter numbers, p-values, or sample sizes.");
        sb.AppendLine("2. Do not confuse correlation with causation.");
        sb.AppendLine("3. Do not generalize small or convenience samples to entire populations.");
        sb.AppendLine("4. Acknowledge any stated statistical limitations.");
        sb.AppendLine();
        sb.AppendLine($"Method: {result.MethodDisplayName}");
        sb.AppendLine($"Variable / Question: {result.VariableSummaryTitle}");
        sb.AppendLine($"Source: {result.ProvenanceSummary}");
        sb.AppendLine($"Sample Size: {result.SampleSize}, Valid: {result.ValidCount}, Missing: {result.MissingCount}, Excluded: {result.ExcludedCount}");
        if (!string.IsNullOrWhiteSpace(result.PrimaryStatisticLabel) && result.PrimaryStatisticValue.HasValue)
        {
            sb.AppendLine($"Primary Statistic: {result.PrimaryStatisticLabel} = {result.PrimaryStatisticValue:F4}, p = {(result.PValue.HasValue ? result.PValue.Value.ToString("F4") : "N/A")}");
        }
        foreach (var t in result.Tables)
        {
            sb.AppendLine($"Table: {t.Title}");
            sb.AppendLine(string.Join(" | ", t.Headers));
            foreach (var r in t.Rows.Take(20)) sb.AppendLine(string.Join(" | ", r));
        }
        if (result.AssumptionsAndLimitations.Count > 0)
        {
            sb.AppendLine("Limitations:");
            foreach (var lim in result.AssumptionsAndLimitations) sb.AppendLine($"- {lim}");
        }

        try
        {
            var resp = await aiGeneration.GenerateTextAsync(
                new AiExecutionRouteOverride(TaskRole: AiTaskRole.ResearchAssistant),
                "Write concise, rigorous, evidence-grounded academic interpretation based strictly on the provided deterministic statistical output.",
                sb.ToString(),
                workspaceId: workspaceId,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (!resp.Succeeded)
            {
                return (false, string.Empty, resp.ReturnedModelId,
                    $"AI interpretation could not be generated ({resp.ErrorMessage ?? "provider unavailable"}). Your deterministic statistical results remain unaffected and fully usable offline.");
            }

            return (true, resp.Content, resp.ReturnedModelId, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Optional AI academic interpretation failed for workspace {WorkspaceId}", workspaceId);
            return (false, string.Empty, null,
                $"AI interpretation is currently unavailable ({ex.Message}). Your deterministic statistical results remain unaffected and fully usable offline.");
        }
    }

    public async Task<(bool Succeeded, string Message)> InsertResultIntoReportAsync(
        Guid workspaceId,
        Guid targetSectionId,
        StatisticalAnalysisResultDto result,
        ChartCustomizationOptions? chartOptions,
        string? academicInterpretation,
        bool includeChart,
        bool includeTable,
        bool includeInterpretation,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var doc = await documentService.GetOrInitializeForWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
            var targetSummary = doc.Sections.FirstOrDefault(s => s.Id == targetSectionId)
                ?? doc.Sections.FirstOrDefault();
            if (targetSummary is null)
            {
                return (false, "No eligible section was found in the active Research Writer document.");
            }

            var detail = await documentService.GetSectionAsync(workspaceId, targetSummary.Id, cancellationToken).ConfigureAwait(false);
            if (detail is null)
            {
                return (false, "Could not load the target Research Writer section.");
            }

            var blocks = detail.Content.Blocks.ToList();
            var insertedParts = new List<string>();
            var plainSb = new StringBuilder(detail.PlainTextSnapshot ?? string.Empty);

            if (includeTable && result.Tables.Count > 0)
            {
                var t = result.Tables[0];
                var tableRows = new List<StructuredTableRow> { new(t.Headers) };
                foreach (var row in t.Rows) tableRows.Add(new StructuredTableRow(row));

                blocks.Add(new StructuredBlock(
                    "paragraph",
                    Runs: [new StructuredInlineRun($"{t.Title} (n = {result.ValidCount}; Source: {result.ProvenanceSummary})", Bold: true)]));
                blocks.Add(new StructuredBlock("table", TableRows: tableRows));
                if (!string.IsNullOrWhiteSpace(t.Footnote))
                {
                    blocks.Add(new StructuredBlock("paragraph", Runs: [new StructuredInlineRun($"Note: {t.Footnote}", Italic: true)]));
                }

                plainSb.AppendLine().AppendLine($"{t.Title} (n = {result.ValidCount})");
                plainSb.AppendLine(string.Join(" | ", t.Headers));
                foreach (var row in t.Rows) plainSb.AppendLine(string.Join(" | ", row));
                insertedParts.Add("statistical table");
            }

            if (includeChart)
            {
                var rendered = chartRenderer.RenderChart(result, chartOptions ?? new ChartCustomizationOptions(result.RecommendedChartType));
                blocks.Add(new StructuredBlock(
                    "paragraph",
                    Runs: [new StructuredInlineRun($"[{rendered.Caption}]", Italic: true)]));
                plainSb.AppendLine().AppendLine($"[{rendered.Caption}]");
                insertedParts.Add("figure caption & provenance");
            }

            if (includeInterpretation && !string.IsNullOrWhiteSpace(academicInterpretation))
            {
                blocks.Add(new StructuredBlock(
                    "paragraph",
                    Runs: [new StructuredInlineRun(academicInterpretation.Trim())]));
                plainSb.AppendLine().AppendLine(academicInterpretation.Trim());
                insertedParts.Add("academic interpretation");
            }

            if (insertedParts.Count == 0)
            {
                return (false, "Select at least one component (table, chart, or interpretation) to insert.");
            }

            var saveRes = await documentService.SaveSectionContentAsync(new SaveSectionContentRequest(
                WorkspaceId: workspaceId,
                SectionId: detail.Id,
                Content: detail.Content with { Blocks = blocks },
                PlainTextSnapshot: plainSb.ToString().Trim(),
                ExpectedConcurrencyVersion: detail.ConcurrencyVersion), cancellationToken).ConfigureAwait(false);

            return saveRes.Succeeded
                ? (true, $"Appended {string.Join(", ", insertedParts)} into \"{detail.Title}\" without overwriting existing manuscript content.")
                : (false, saveRes.ErrorMessage ?? "Could not save updated report section.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to insert analysis result into report section {SectionId}", targetSectionId);
            return (false, $"Could not insert into report: {ex.Message}");
        }
    }
}
