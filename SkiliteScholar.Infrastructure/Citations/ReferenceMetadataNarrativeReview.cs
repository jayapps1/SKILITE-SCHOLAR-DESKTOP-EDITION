using System.Text.Json;
using System.Text.RegularExpressions;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Infrastructure.Citations;

internal sealed record MetadataNarrativeFinding(Guid ReferenceId, string Field, string PreviousValue, string Message);

/// <summary>Advisory only: generated citation labels can refresh, but accepted narrative claims require researcher review.</summary>
internal static class ReferenceMetadataNarrativeReview
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<MetadataNarrativeFinding> Detect(IReadOnlyList<StructuredBlock> blocks,
        IEnumerable<ReferenceMetadataRevision> history, IReadOnlyDictionary<Guid, WorkspaceReferenceDto> references)
    {
        var text = string.Join(" ", StructuredContentTraversal.EnumerateRuns(blocks).Where(run => !run.CitationAnchorId.HasValue).Select(run => run.Text));
        var findings = new List<MetadataNarrativeFinding>();
        if (string.IsNullOrWhiteSpace(text)) return findings;
        foreach (var group in history.GroupBy(item => item.ReferenceId))
        {
            if (!references.TryGetValue(group.Key, out var reference)) continue;
            var revisions = group.OrderByDescending(item => item.Revision).Select(item =>
                (Before: JsonSerializer.Deserialize<Dictionary<string, string?>>(item.BeforeJson, JsonOptions)!,
                 After: JsonSerializer.Deserialize<Dictionary<string, string?>>(item.AfterJson, JsonOptions)!)).ToArray();
            foreach (var field in new[] { "year", "authors", "title" })
            {
                var changed = revisions.FirstOrDefault(item => item.Before.GetValueOrDefault(field) != item.After.GetValueOrDefault(field));
                if (changed.Before is null) continue;
                var oldValue = changed.Before.GetValueOrDefault(field);
                var newValue = changed.After.GetValueOrDefault(field);
                if (string.IsNullOrWhiteSpace(oldValue)) continue;
                string? current = field switch
                {
                    "year" => reference.PublicationYear?.ToString(), "title" => reference.Title,
                    _ => JsonSerializer.Serialize(reference.Authors.OrderBy(a => a.DisplayOrder).Select(a =>
                        new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToArray(), JsonOptions)
                };
                if (newValue != current) continue; // An out-of-date revision is not the current correction.
                var candidates = new List<string>();
                if (field == "authors")
                {
                    var previousAuthors = JsonSerializer.Deserialize<ReferenceAuthorInput[]>(oldValue, JsonOptions) ?? [];
                    foreach (var author in previousAuthors)
                    {
                        if (reference.Authors.Any(a => a.DisplayName == author.DisplayName)) continue;
                        candidates.Add(!string.IsNullOrWhiteSpace(author.FamilyName) && !reference.Authors.Any(a => a.FamilyName == author.FamilyName)
                            ? author.FamilyName : author.DisplayName);
                    }
                }
                else candidates.Add(oldValue);
                var mentioned = candidates.FirstOrDefault(value => value.Length > 1
                    && Regex.IsMatch(text, @"(?<!\p{L}|\p{N})" + Regex.Escape(value) + @"(?!\p{L}|\p{N})", RegexOptions.IgnoreCase));
                if (mentioned is not null)
                    findings.Add(new(reference.Id, field, mentioned,
                        $"Publication {field} metadata was corrected, but accepted prose still mentions '{mentioned}'. Review the claim and its attribution; no prose was rewritten."));
            }
        }
        return findings;
    }
}
