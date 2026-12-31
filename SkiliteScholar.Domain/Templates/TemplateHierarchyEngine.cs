using System.Text.RegularExpressions;

namespace SkiliteScholar.Domain.Templates;

public sealed record NumberedSectionDisplay(Guid SectionId, string DisplayNumber, string DisplayTitle, int Depth);

/// <summary>
/// Validates section hierarchies (cycles, max depth) and computes display numbering without
/// duplicating numbers already embedded in imported institutional headings.
/// </summary>
public static partial class TemplateHierarchyEngine
{
    [GeneratedRegex(@"^(?:CHAPTER\s+(?:\d+|[IVXLCDM]+|ONE|TWO|THREE|FOUR|FIVE|SIX|SEVEN|EIGHT|NINE|TEN)\b|\d+(?:\.\d+)*\.?\s+|[A-Z]\.\d+\s+|APPENDIX\s+[A-Z0-9]+\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex LeadingNumberRegex();

    public static void ValidateHierarchy(IReadOnlyList<ResearchTemplateSection> sections)
    {
        var byId = sections.ToDictionary(s => s.Id);

        foreach (var section in sections)
        {
            if (section.ParentSectionId == section.Id)
            {
                throw new InvalidOperationException($"Section \"{section.Title}\" cannot be its own parent.");
            }

            var visited = new HashSet<Guid> { section.Id };
            var currentParent = section.ParentSectionId;
            var depth = 0;

            while (currentParent.HasValue)
            {
                if (!byId.TryGetValue(currentParent.Value, out var parent))
                {
                    throw new InvalidOperationException($"Section \"{section.Title}\" references a parent section that does not belong to this template.");
                }

                if (!visited.Add(parent.Id))
                {
                    throw new InvalidOperationException($"Cyclic parent-child relationship detected involving section \"{section.Title}\".");
                }

                depth++;
                if (depth > ResearchTemplateSection.MaxNestingDepth)
                {
                    throw new InvalidOperationException(
                        $"Section \"{section.Title}\" exceeds the maximum nesting depth of {ResearchTemplateSection.MaxNestingDepth}.");
                }

                currentParent = parent.ParentSectionId;
            }

            section.NestingLevel = depth;
        }
    }

    public static IReadOnlyDictionary<Guid, NumberedSectionDisplay> ComputeDisplayNumbering(
        IReadOnlyList<ResearchTemplateSection> sections,
        TemplateFormattingOptions formatting)
    {
        var result = new Dictionary<Guid, NumberedSectionDisplay>(sections.Count);
        var childrenByParent = sections
            .GroupBy(s => s.ParentSectionId ?? Guid.Empty)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.DisplayOrder).ToList());

        var chapterCounter = 0;
        var appendixCounter = 0;
        var appendixContainers = sections.Where(s =>
                s.Classification == SectionClassification.Appendix &&
                string.Equals(s.Title.Trim().TrimEnd(':'), "Appendices", StringComparison.OrdinalIgnoreCase))
            .Select(s => s.Id).ToHashSet();

        void Walk(Guid parentKey, string parentNumber, int depth)
        {
            if (!childrenByParent.TryGetValue(parentKey, out var children))
            {
                return;
            }

            var localCounter = 0;
            foreach (var sec in children)
            {
                var number = string.Empty;
                var hasEmbeddedNumber = LeadingNumberRegex().IsMatch(sec.Title.Trim());

                if (!string.IsNullOrWhiteSpace(sec.CustomNumberingPrefix))
                {
                    number = sec.CustomNumberingPrefix.Trim();
                }
                else if (sec.IsNumbered && !appendixContainers.Contains(sec.Id) &&
                         sec.Classification is not (SectionClassification.PreliminaryPage or SectionClassification.References))
                {
                    if (depth == 0 || appendixContainers.Contains(parentKey))
                    {
                        if (sec.Classification == SectionClassification.Appendix)
                        {
                            appendixCounter++;
                            var letter = GetAlphabeticLabel(appendixCounter);
                            number = $"Appendix {letter}";
                        }
                        else if (depth == 0 && formatting.EnableChapterNumbering)
                        {
                            chapterCounter++;
                            number = chapterCounter.ToString();
                        }
                    }
                    else if (formatting.EnableSectionNumbering)
                    {
                        localCounter++;
                        number = string.IsNullOrEmpty(parentNumber)
                            ? localCounter.ToString()
                            : $"{parentNumber}.{localCounter}";
                    }
                }

                // Imported prefixes are provenance, not permanent numbering. Keep Title unchanged
                // while displaying the approved current hierarchy after a move or reorder.
                var titleWithoutNumber = hasEmbeddedNumber
                    ? LeadingNumberRegex().Replace(sec.Title.Trim(), string.Empty).TrimStart(' ', ':', '.', '-') : sec.Title;
                if (string.IsNullOrWhiteSpace(titleWithoutNumber)) titleWithoutNumber = sec.Title;
                var displayTitle = string.IsNullOrEmpty(number)
                    ? sec.Title
                    : (depth == 0 && sec.Classification == SectionClassification.Chapter
                        ? $"Chapter {number}: {titleWithoutNumber}"
                        : $"{number} {titleWithoutNumber}");

                result[sec.Id] = new NumberedSectionDisplay(sec.Id, number, displayTitle, depth);

                var childPrefix = appendixContainers.Contains(sec.Id) ? string.Empty :
                    sec.Classification == SectionClassification.Appendix
                    ? GetAlphabeticLabel(Math.Max(1, appendixCounter))
                    : (string.IsNullOrEmpty(number) && depth == 0 && chapterCounter > 0 ? chapterCounter.ToString() : number);

                Walk(sec.Id, childPrefix, depth + 1);
            }
        }

        Walk(Guid.Empty, string.Empty, 0);
        return result;
    }

    /// <summary>Returns an unbounded spreadsheet-style label (A…Z, AA…AZ, BA…), using a one-based index.</summary>
    public static string GetAlphabeticLabel(int oneBasedIndex)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(oneBasedIndex, 1);
        var label = string.Empty;
        while (oneBasedIndex > 0)
        {
            oneBasedIndex--;
            label = (char)('A' + oneBasedIndex % 26) + label;
            oneBasedIndex /= 26;
        }

        return label;
    }

    /// <summary>Combines canonical numbering with a retained imported title without repeating its obsolete prefix.</summary>
    public static string FormatSectionHeading(string title, string? displayNumber)
    {
        if (string.IsNullOrWhiteSpace(displayNumber)) return title;
        var unnumbered = LeadingNumberRegex().Replace(title.Trim(), string.Empty).TrimStart(' ', ':', '.', '-');
        return string.IsNullOrWhiteSpace(unnumbered) ? $"{displayNumber} {title}" : $"{displayNumber} {unnumbered}";
    }

    public static SectionClassification InferClassification(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return SectionClassification.Custom;
        }

        var t = title.Trim().ToLowerInvariant();
        if (t.Contains("cover") || t.Contains("title page") || t.Contains("declaration") || t.Contains("dedication")
            || t.Contains("acknowledgement") || t.Contains("abstract") || t.Contains("table of contents")
            || t.Contains("list of figures") || t.Contains("list of tables") || t.Contains("abbreviations"))
            return SectionClassification.PreliminaryPage;
        if (t.Contains("problem statement") || t.Contains("statement of the problem"))
            return SectionClassification.ProblemStatement;
        if (t.Contains("background"))
            return SectionClassification.Background;
        if (t.Contains("research aim") || t.EndsWith("aim"))
            return SectionClassification.ResearchAim;
        if (t.Contains("objective"))
            return SectionClassification.ResearchObjectives;
        if (t.Contains("research question"))
            return SectionClassification.ResearchQuestions;
        if (t.Contains("literature") || t.Contains("existing system") || t.Contains("related work") || t.Contains("research gap"))
            return SectionClassification.LiteratureReview;
        if (t.Contains("architecture") || t.Contains("use case") || t.Contains("flowchart"))
            return SectionClassification.SystemArchitecture;
        if (t.Contains("database") || t.Contains("entity relationship") || t.Contains("erd"))
            return SectionClassification.DatabaseDesign;
        if (t.Contains("methodology") || t.Contains("requirement") || t.Contains("system design") || t.Contains("system analysis"))
            return SectionClassification.Methodology;
        if (t.Contains("implementation") || t.Contains("development environment") || t.Contains("interface"))
            return SectionClassification.Implementation;
        if (t.Contains("testing") || t.Contains("test case"))
            return SectionClassification.Testing;
        if (t.Contains("result") || t.Contains("finding"))
            return SectionClassification.Results;
        if (t.Contains("recommendation") || t.Contains("future"))
            return SectionClassification.Recommendations;
        if (t.Contains("conclusion") || t.Contains("summary"))
            return SectionClassification.Conclusion;
        if (t.Contains("reference") || t.Contains("bibliography"))
            return SectionClassification.References;
        if (t.Contains("appendix") || t.Contains("appendices"))
            return SectionClassification.Appendix;
        if (t.StartsWith("chapter "))
            return SectionClassification.Chapter;

        return SectionClassification.Custom;
    }
}
