using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Export;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>Exports instrument structure only. Respondent records, GUIDs and provider diagnostics are never rendered.</summary>
public sealed class QuestionnaireInstrumentExportService(IQuestionnaireWorkbenchService questionnaires,
    IDocumentExportProfileService profiles, IDocxDocumentExporter docx, IPdfDocumentExporter pdf) : IQuestionnaireInstrumentExportService
{
    /// <summary>Builds one independent document section per approved questionnaire using existing formatting/pagination.</summary>
    public async Task<CompiledDocumentSnapshot> PreviewAsync(Guid workspaceId, IReadOnlyList<Guid> questionnaireIds,
        QuestionnaireExportAudience audience, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(audience) || questionnaireIds.Count == 0 || questionnaireIds.Distinct().Count() != questionnaireIds.Count)
            throw new ArgumentException("Select distinct approved questionnaires and an export audience.");
        var sections = new List<CompiledSectionItem>();
        foreach (var id in questionnaireIds)
        {
            var instrument = await questionnaires.GetByIdAsync(workspaceId, id, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
            if (instrument.InstrumentApproval is not (InstrumentApprovalState.Approved or InstrumentApprovalState.ReadyForCollection)
                || instrument.Status == Domain.Questionnaires.QuestionnaireStatus.Archived)
                throw new InvalidOperationException("Only current approved instruments can be exported through this workflow.");
            var design = await questionnaires.GetInstrumentDesignAsync(workspaceId, id, cancellationToken).ConfigureAwait(false);
            if (design.Items.Any(i => i.ContentReview == QuestionnaireContentReviewState.Rejected))
                throw new InvalidOperationException("Resolve rejected content before exporting an approved instrument.");
            var blocks = QuestionnaireInstrumentRendering.Build(instrument, design, audience);
            var plainText = QuestionnaireInstrumentRendering.PlainText(blocks);
            sections.Add(new(instrument.Id, null, "", instrument.Title, instrument.Title, 0, SectionClassification.Appendix,
                blocks, plainText, plainText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, 1));
        }
        var profile = await profiles.GetOrInitializeProfileAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        profile = profile with { IncludeCoverPage = false, IncludeTitlePage = false, IncludeTableOfContents = false, IncludeReferences = false,
            IncludeDeclaration = false, IncludeCertification = false, IncludeDedication = false, IncludeAcknowledgements = false,
            IncludeAbstract = false, IncludeListOfFigures = false, IncludeListOfTables = false, IncludeListOfAbbreviations = false,
            HeaderText = "", FooterText = "", ResearchTitle = "Research questionnaires" };
        var request = new ExportCompilationRequest(workspaceId, IncludeCoverPage: false, IncludeTableOfContents: false,
            IncludeListOfFigures: false, IncludeListOfTables: false, IncludeReferences: false, IncludeAppendices: true);
        var pagination = AcademicDocumentCompiler.PaginateDocument(profile, request, false, false, false, false, false, false,
            sections, [], [], [], new Dictionary<Guid, string>());
        return new(Guid.NewGuid(), workspaceId, Guid.Empty, 1, "Research questionnaires", "Research questionnaires", "Approved instruments",
            CitationStyleOption.APA, PartialExportCitationPolicy.PreserveCompleteDocumentNumbering, DateTimeOffset.UtcNow,
            profile, request, new(false, 0, 0, []), pagination.Sections, [], [], [], [], pagination.Pages);
    }

    public async Task<long> ExportAsync(Guid workspaceId, IReadOnlyList<Guid> questionnaireIds, QuestionnaireExportAudience audience,
        ExportFormat format, string outputPath, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(format)) throw new ArgumentException("Choose DOCX or PDF.");
        var snapshot = await PreviewAsync(workspaceId, questionnaireIds, audience, cancellationToken).ConfigureAwait(false);
        return format == ExportFormat.Docx ? await docx.ExportAsync(snapshot, outputPath, cancellationToken).ConfigureAwait(false)
            : await pdf.ExportAsync(snapshot, outputPath, cancellationToken).ConfigureAwait(false);
    }
}
