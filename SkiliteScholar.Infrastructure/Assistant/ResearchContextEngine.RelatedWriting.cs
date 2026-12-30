using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Assistant;

namespace SkiliteScholar.Infrastructure.Assistant;

public sealed partial class ResearchContextEngine
{
    /// <summary>Retrieve only bounded canonical writing from this workspace. Heading references
    /// select actual document sections; they never assign academic purpose by chapter number.</summary>
    private async Task<IReadOnlyList<RelatedWritingContext>> LoadRelatedWritingAsync(BuildResearchContextRequest request,
        List<string> exclusions, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var sections = await db.ResearchDocumentSections.AsNoTracking()
            .Where(s => !s.IsArchivedByTemplateSync && db.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == request.WorkspaceId))
            .OrderBy(s => s.DisplayOrder)
            .Select(s => new { s.Id, s.TemplateSectionId, s.Title, s.DisplayNumber, s.DisplayOrder, s.ConcurrencyVersion,
                Truncated = s.PlainTextSnapshot.Length > 2400,
                Text = s.PlainTextSnapshot.Length > 2400 ? s.PlainTextSnapshot.Substring(0, 2400) : s.PlainTextSnapshot })
            .Take(100).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (request.WriterDocumentSectionId.HasValue && !await db.ResearchDocumentSections.AnyAsync(s =>
                s.Id == request.WriterDocumentSectionId.Value && !s.IsArchivedByTemplateSync &&
                db.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == request.WorkspaceId), cancellationToken).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The selected manuscript section is unavailable in this workspace.");
        if (sections.Count == 100) exclusions.Add("Related writing considers at most 100 canonical sections; use a narrower section request for longer documents.");
        var selected = sections.FirstOrDefault(s => s.Id == request.WriterDocumentSectionId || s.TemplateSectionId == request.SelectedSectionId && request.SelectedSectionId.HasValue);
        var terms = Regex.Matches(request.UserPrompt.ToLowerInvariant(), @"[\p{L}\p{N}]{4,}").Select(m => m.Value).Distinct().ToArray();
        var reference = Regex.Match(request.UserPrompt, @"\b(?:chapter|section)\s+(\d+(?:\.\d+)*|one|two|three|four|five|six|seven|eight|nine|ten)\b", RegexOptions.IgnoreCase);
        var label = reference.Success ? reference.Groups[1].Value.ToLowerInvariant() : null;
        var words = new[] { "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten" };
        if (label is not null && Array.IndexOf(words, label) is var index && index >= 0) label = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var ranked = sections.Where(s => s.Id != request.WriterDocumentSectionId && !string.IsNullOrWhiteSpace(s.Text))
            .OrderByDescending(s => label is not null && (s.DisplayNumber == label || s.DisplayNumber.StartsWith(label + ".", StringComparison.Ordinal)) ? 100 : 0)
            .ThenByDescending(s => terms.Count(term => s.Title.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(s => selected is null ? s.DisplayOrder : Math.Abs(s.DisplayOrder - selected.DisplayOrder));
        var result = new List<RelatedWritingContext>();
        var remaining = Math.Max(0, request.MaxInputTokenBudget / 5);
        foreach (var section in ranked.Take(12))
        {
            // Keep a complete paragraph when possible so a citation/qualification is not cut in half.
            var paragraphs = Regex.Split(section.Text, @"\r?\n\s*\r?\n");
            var completeParagraphs = section.Truncated ? paragraphs.SkipLast(1) : paragraphs.AsEnumerable();
            var excerpt = string.Join("\n\n", completeParagraphs.TakeWhile(p => p.Length <= 1000).Take(2));
            if (string.IsNullOrWhiteSpace(excerpt) || budgetService.EstimateTokens(excerpt) + 30 > remaining)
            { exclusions.Add($"Related manuscript excerpt omitted for the bounded context budget: {section.Title}."); continue; }
            result.Add(new(section.Id, $"{section.DisplayNumber} {section.Title}".Trim(), section.ConcurrencyVersion, excerpt));
            remaining -= budgetService.EstimateTokens(excerpt) + 30;
            if (result.Count == 5) break;
        }
        return result;
    }
}
