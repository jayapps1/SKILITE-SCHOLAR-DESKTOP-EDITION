using SkiliteScholar.Application.Templates;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Infrastructure.Templates;

/// <summary>
/// Unified institutional template importer that validates the selected file extension
/// and binary signature, then delegates to <see cref="IPdfTemplateImporter"/> or
/// <see cref="IDocxTemplateImporter"/>.
/// </summary>
public sealed class UnifiedTemplateFileImporter(
    IDocxTemplateImporter docxImporter,
    IPdfTemplateImporter pdfImporter) : ITemplateFileImporter
{
    public async Task<DocxImportPreviewResult> InspectFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new DocxImportPreviewResult(
                false, null, null, null, [], TemplateFormattingDto.Default, [], false,
                "The selected template file could not be found.");
        }

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".pdf")
        {
            return await pdfImporter.InspectPdfAsync(filePath, cancellationToken).ConfigureAwait(false);
        }

        if (ext == ".docx")
        {
            return await docxImporter.InspectDocxAsync(filePath, cancellationToken).ConfigureAwait(false);
        }

        if (ext == ".doc")
        {
            return new DocxImportPreviewResult(
                false, null, Path.GetFileName(filePath), null, [], TemplateFormattingDto.Default, [], false,
                "Legacy .doc files are not supported. Save the template as .docx or export it as a readable .pdf and try again.");
        }

        if (ext == ".docm")
        {
            return new DocxImportPreviewResult(
                false, null, Path.GetFileName(filePath), null, [], TemplateFormattingDto.Default, [], false,
                "Macro-enabled Word documents (.docm) are rejected for security. Save as a standard .docx or .pdf file.");
        }

        return new DocxImportPreviewResult(
            false, null, Path.GetFileName(filePath), null, [], TemplateFormattingDto.Default, [], false,
            $"Unsupported template format \"{ext}\". Please choose an institutional PDF (.pdf) or Word (.docx) file.");
    }
}
