using SkiliteScholar.Application.Export;
using SkiliteScholar.Domain.Export;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Internal research relationships appear only when the researcher selects a review copy.</summary>
public enum QuestionnaireExportAudience { Respondent, ResearcherReview }

public interface IQuestionnaireInstrumentExportService
{
    /// <summary>Compiles approved instruments through existing document pagination without editing chapters.</summary>
    Task<CompiledDocumentSnapshot> PreviewAsync(Guid workspaceId, IReadOnlyList<Guid> questionnaireIds,
        QuestionnaireExportAudience audience, CancellationToken cancellationToken = default);
    /// <summary>Writes a standalone DOCX or PDF using the existing document exporters.</summary>
    Task<long> ExportAsync(Guid workspaceId, IReadOnlyList<Guid> questionnaireIds, QuestionnaireExportAudience audience,
        ExportFormat format, string outputPath, CancellationToken cancellationToken = default);
}
