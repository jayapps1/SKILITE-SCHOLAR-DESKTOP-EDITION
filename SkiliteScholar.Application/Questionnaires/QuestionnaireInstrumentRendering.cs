using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>One structure-only rendering path for preview, standalone export and Writer appendices.</summary>
public static class QuestionnaireInstrumentRendering
{
    /// <summary>Never reads respondent rows or renders internal identities, provider input or mapping confidence.</summary>
    public static IReadOnlyList<StructuredBlock> Build(QuestionnaireDetailDto instrument,
        QuestionnaireInstrumentDesign design, QuestionnaireExportAudience audience)
    {
        var blocks = new List<StructuredBlock>();
        void Paragraph(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text)) blocks.Add(new("paragraph", Runs: [new(text)]));
        }
        if (instrument.IsSimulated) Paragraph(QuestionnaireClassification.SimulatedLabel);
        Paragraph(design.Introduction); Paragraph(design.Instructions); Paragraph(design.ConsentWording);
        string? sectionTitle = null;
        foreach (var item in instrument.Questions.OrderBy(q => design.Sections.SingleOrDefault(s => s.Id == design.Items.SingleOrDefault(i => i.QuestionId == q.Id)?.SectionId)?.DisplayOrder ?? -1).ThenBy(q => q.DisplayOrder))
        {
            var metadata = design.Items.SingleOrDefault(i => i.QuestionId == item.Id);
            if (item.SectionTitle != sectionTitle && !string.IsNullOrWhiteSpace(item.SectionTitle))
            {
                blocks.Add(new("heading2", Runs: [new(item.SectionTitle)]));
                Paragraph(design.Sections.SingleOrDefault(s => s.Id == metadata?.SectionId)?.Instructions);
            }
            sectionTitle = item.SectionTitle;
            Paragraph($"{item.VariableCode}. {item.QuestionText}{(item.IsRequired ? " * Required" : "")}");
            if (QuestionnaireQuestionTypes.IsGrid(item.QuestionType) && metadata is not null)
            {
                var rows = new List<StructuredTableRow> { new(new[] { "Item" }.Concat(metadata.GridColumns).ToArray()) };
                rows.AddRange(metadata.GridRows.Select(row => new StructuredTableRow(new[] { row }
                    .Concat(metadata.GridColumns.Select(_ => "[ ]")).ToArray())));
                blocks.Add(new("table", TableRows: rows));
                Paragraph(item.QuestionType == QuestionnaireQuestionType.MultipleChoiceGrid ? "Select one answer per row." : "Select all applicable answers in each row.");
            }
            else
            {
                foreach (var option in item.Options.OrderBy(o => o.DisplayOrder)) Paragraph("[ ] " + option.Label);
                if (item.QuestionType == QuestionnaireQuestionType.Ranking) Paragraph("Rank each option once in order of preference.");
                if (item.Options.Count == 0) Paragraph("Response: __________________________________________________");
            }
            if (item.ScaleMin.HasValue || item.ScaleMax.HasValue)
                Paragraph($"Scale: {item.ScaleMin} {item.ScaleMinLabel} to {item.ScaleMax} {item.ScaleMaxLabel}");
            if (metadata is not null)
            {
                if (metadata.AllowOtherOption) Paragraph("[ ] " + metadata.OtherOptionLabel + ": ______________________________");
                if (metadata.MinimumSelections.HasValue || metadata.MaximumSelections.HasValue) Paragraph($"Selections: minimum {metadata.MinimumSelections?.ToString() ?? "none"}; maximum {metadata.MaximumSelections?.ToString() ?? "none"}.");
                if (metadata.MinimumTextLength.HasValue || metadata.MaximumTextLength.HasValue) Paragraph($"Text length: minimum {metadata.MinimumTextLength?.ToString() ?? "none"}; maximum {metadata.MaximumTextLength?.ToString() ?? "none"} characters.");
                if (metadata.MinimumNumericValue.HasValue || metadata.MaximumNumericValue.HasValue) Paragraph($"Numeric bounds: {metadata.MinimumNumericValue?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unbounded"} to {metadata.MaximumNumericValue?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unbounded"}.");
                if (metadata.Origin == QuestionnaireItemOrigin.AdaptedPublishedInstrument)
                { Paragraph("Adapted from: " + metadata.Attribution); Paragraph(metadata.UseRestrictions); }
            }
            foreach (var branch in design.Branches.Where(b => b.QuestionId == item.Id))
                Paragraph($"If you select {branch.Answer}: " + (branch.EndParticipation ? "end participation."
                    : "continue to " + design.Sections.Single(s => s.Id == branch.DestinationSectionId).Title + "."));
            if (audience == QuestionnaireExportAudience.ResearcherReview)
                Paragraph($"Researcher review: {item.Mappings.Count} stored relationships. Construct: {metadata?.Construct ?? "not documented"}. Analysis: {metadata?.AnalysisMethod ?? "not documented"}. {QuestionnaireQuestionTypes.AnalysisAvailability(item.QuestionType)}");
        }
        Paragraph(design.ClosingStatement);
        return blocks;
    }

    /// <summary>Accessible text preview includes grid cells while preserving their table structure in exports.</summary>
    public static string PlainText(IReadOnlyList<StructuredBlock> blocks) => string.Join("\n", blocks.Select(b =>
        b.TableRows is not null ? string.Join("\n", b.TableRows.Select(r => string.Join(" | ", r.VisibleCells)))
            : string.Concat(b.Runs?.Select(r => r.Text) ?? [])));
}
