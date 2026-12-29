using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>
/// Safe, offline Excel (.xlsx via Open XML SDK) and RFC 4180 CSV dataset importer.
/// Never executes spreadsheet macros, external formulas, or embedded content.
/// Preserves raw response values separately from cleaned values and records dataset revision provenance.
/// </summary>
public sealed class TabularDatasetImportService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider,
    ILogger<TabularDatasetImportService> logger) : ITabularDatasetImportService
{
    public const long MaxTabularFileBytes = 25 * 1024 * 1024; // 25 MB safety limit
    private const int PreviewRowLimit = 15;

    public async Task<TabularImportPreviewResult> InspectFileAsync(
        string filePath,
        string? worksheetName = null,
        int? headerRowIndex = null,
        IReadOnlyList<QuestionnaireQuestionDto>? existingQuestions = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(() => InspectCore(filePath, worksheetName, headerRowIndex, existingQuestions, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<TabularImportOutcome> CommitImportAsync(
        CommitTabularImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var researcherId = currentUser.ResearcherId.Value;

        var preview = await InspectFileAsync(
            request.SourceFilePath,
            request.SelectedWorksheetName,
            request.HeaderRowIndex,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!preview.Succeeded)
        {
            return new TabularImportOutcome(false, null, 0, 0, 0, preview.Warnings, preview.ErrorMessage);
        }

        var (allRows, _, _, parseError) = ReadTabularRows(request.SourceFilePath, preview.SelectedWorksheetName, cancellationToken);
        if (parseError is not null)
        {
            return new TabularImportOutcome(false, null, 0, 0, 0, [], parseError);
        }

        var includedMappings = request.ColumnMappings.Where(m => m.IncludeColumn).ToList();
        if (includedMappings.Count == 0)
        {
            return new TabularImportOutcome(false, null, 0, 0, 0, [], "Select at least one column to import.");
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var wsStatus = await db.Workspaces.AsNoTracking().Where(w => w.Id == request.WorkspaceId).Select(w => w.Status).FirstAsync(cancellationToken).ConfigureAwait(false);
        if (wsStatus == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        ResearchQuestionnaire questionnaire;
        if (request.TargetQuestionnaireId.HasValue)
        {
            questionnaire = await db.ResearchQuestionnaires
                .Include(q => q.Questions).ThenInclude(qn => qn.Options)
                .Include(q => q.Respondents).ThenInclude(r => r.Values)
                .Include(q => q.Revisions)
                .AsSplitQuery()
                .FirstOrDefaultAsync(q => q.Id == request.TargetQuestionnaireId.Value && q.WorkspaceId == request.WorkspaceId && q.ResearcherId == researcherId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Target questionnaire not found or unauthorized.");
        }
        else
        {
            var title = string.IsNullOrWhiteSpace(request.NewQuestionnaireTitle)
                ? Path.GetFileNameWithoutExtension(preview.OriginalFileName ?? "Imported Dataset")
                : request.NewQuestionnaireTitle.Trim();

            questionnaire = new ResearchQuestionnaire
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                ResearcherId = researcherId,
                Title = title.Length > ResearchQuestionnaire.MaxTitleLength ? title[..ResearchQuestionnaire.MaxTitleLength] : title,
                Description = string.IsNullOrWhiteSpace(request.NewQuestionnaireDescription) ? null : request.NewQuestionnaireDescription.Trim(),
                Status = QuestionnaireStatus.Active,
                SourceType = preview.SourceType,
                DatasetRevision = 0,
                OriginalSourceFileName = preview.OriginalFileName,
                OriginalSourceFileHash = preview.FileContentHash,
                SourceWorksheetName = preview.SelectedWorksheetName,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
            db.ResearchQuestionnaires.Add(questionnaire);
        }

        if (questionnaire.Revisions.Any(r => r.FileContentHash == preview.FileContentHash && r.WorksheetName == preview.SelectedWorksheetName))
            return new TabularImportOutcome(true, questionnaire.Id, 0, 0, 0, ["This exact file and worksheet was already imported; no response rows were duplicated."], null);
        // Map or create questions for each non-timestamp included column.
        var questionByColumnIndex = new Dictionary<int, QuestionnaireQuestion>();
        var timestampColumnIndex = includedMappings.FirstOrDefault(m => m.TreatAsTimestampMetadata)?.ColumnIndex;
        var existingById = questionnaire.Questions.ToDictionary(q => q.Id);
        var nextDisplayOrder = questionnaire.Questions.Count;
        var questionsCreated = 0;

        foreach (var col in includedMappings.Where(m => !m.TreatAsTimestampMetadata))
        {
            var headerMatch = questionnaire.Questions.SingleOrDefault(q => string.Equals(q.OriginalColumnHeader, preview.Columns.FirstOrDefault(c => c.ColumnIndex == col.ColumnIndex)?.RawHeader, StringComparison.OrdinalIgnoreCase));
            if (!col.TargetExistingQuestionId.HasValue && headerMatch is not null)
            { questionByColumnIndex[col.ColumnIndex] = headerMatch; continue; }
            if (col.TargetExistingQuestionId.HasValue && existingById.TryGetValue(col.TargetExistingQuestionId.Value, out var existingQ))
            {
                if (!string.IsNullOrWhiteSpace(col.QuestionText) && (existingQ.QuestionText != col.QuestionText.Trim() || existingQ.QuestionType != col.QuestionType))
                {
                    if (existingQ.Mappings.Count > 0 || existingQ.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual)
                        existingQ.MappingStatus = QuestionnaireMappingStatus.RequiresReview;
                    existingQ.QuestionText = col.QuestionText.Trim(); existingQ.QuestionType = col.QuestionType;
                    existingQ.SuggestedMappingJson = null;
                }
                questionByColumnIndex[col.ColumnIndex] = existingQ;
                continue;
            }
            if (col.TargetExistingQuestionId.HasValue) throw new UnauthorizedAccessException("The mapped question must belong to this questionnaire.");

            var rawHeader = preview.Columns.FirstOrDefault(c => c.ColumnIndex == col.ColumnIndex)?.RawHeader;
            var qText = string.IsNullOrWhiteSpace(col.QuestionText) ? (rawHeader ?? $"Column {col.ColumnIndex + 1}") : col.QuestionText.Trim();
            var newQ = new QuestionnaireQuestion
            {
                Id = Guid.NewGuid(),
                QuestionnaireId = questionnaire.Id,
                SectionTitle = string.IsNullOrWhiteSpace(col.SectionTitle) ? "Imported Variables" : col.SectionTitle.Trim(),
                VariableCode = QuestionnaireClassification.OriginalCode(qText, nextDisplayOrder),
                QuestionText = qText.Length > QuestionnaireQuestion.MaxQuestionTextLength ? qText[..QuestionnaireQuestion.MaxQuestionTextLength] : qText,
                QuestionType = col.QuestionType,
                IsRequired = col.IsRequired,
                DisplayOrder = nextDisplayOrder++,
                ScaleMin = col.QuestionType == QuestionnaireQuestionType.LikertScale ? 1 : null,
                ScaleMax = col.QuestionType == QuestionnaireQuestionType.LikertScale ? 5 : null,
                OriginalColumnHeader = rawHeader,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };

            QuestionnaireClassification.Apply(newQ);
            if (QuestionnaireClassification.Label(qText) == "test data acknowledgement") questionnaire.IsSimulated = true;
            var opts = (col.OptionLabels ?? []).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            for (var oi = 0; oi < opts.Count; oi++)
            {
                var opt = new QuestionnaireQuestionOption
                {
                    Id = Guid.NewGuid(),
                    QuestionId = newQ.Id,
                    Label = opts[oi].Length > QuestionnaireQuestionOption.MaxLabelLength ? opts[oi][..QuestionnaireQuestionOption.MaxLabelLength] : opts[oi],
                    NumericValue = col.QuestionType == QuestionnaireQuestionType.LikertScale ? oi + 1 : null,
                    DisplayOrder = oi
                };
                newQ.Options.Add(opt);
                db.QuestionnaireQuestionOptions.Add(opt);
            }

            questionnaire.Questions.Add(newQ);
            db.QuestionnaireQuestions.Add(newQ);
            questionByColumnIndex[col.ColumnIndex] = newQ;
            questionsCreated++;
        }

        var usedCodes = questionnaire.Respondents.Select(r => r.RespondentCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingByExtId = questionnaire.Respondents
            .Where(r => !string.IsNullOrWhiteSpace(r.ExternalResponseId))
            .ToDictionary(r => r.ExternalResponseId!, StringComparer.OrdinalIgnoreCase);
        var headerRow = allRows[request.HeaderRowIndex];
        var rowIdColIdx = -1;
        if (!string.IsNullOrWhiteSpace(request.RowIdentityColumnHeader))
        {
            for (var c = 0; c < headerRow.Count; c++)
            {
                if (string.Equals(headerRow[c]?.Trim(), request.RowIdentityColumnHeader.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    rowIdColIdx = c;
                    break;
                }
            }
        }

        var nextSeq = questionnaire.Respondents.Count + 1;
        var importedRows = 0;
        var duplicateIdSkipped = 0;
        var warningCount = 0;
        var importWarnings = new List<string>(preview.Warnings);

        for (var rIdx = request.HeaderRowIndex + 1; rIdx < allRows.Count; rIdx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = allRows[rIdx];
            if (row.All(string.IsNullOrWhiteSpace)) continue;

            var externalRowId = rowIdColIdx >= 0 && rowIdColIdx < row.Count && !string.IsNullOrWhiteSpace(row[rowIdColIdx])
                ? row[rowIdColIdx].Trim()
                : null;

            if (!string.IsNullOrWhiteSpace(externalRowId) && existingByExtId.ContainsKey(externalRowId))
            {
                duplicateIdSkipped++;
                importWarnings.Add($"Skipped duplicate response ID '{externalRowId}' (row {rIdx + 1}) during team merge; review existing record to resolve conflicts.");
                continue;
            }

            string code;
            do { code = $"R-{nextSeq++:D3}"; } while (!usedCodes.Add(code));

            DateTime? submittedUtc = null;
            if (timestampColumnIndex.HasValue && timestampColumnIndex.Value < row.Count)
            {
                var rawTs = row[timestampColumnIndex.Value];
                if (DateTime.TryParse(rawTs, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedTs))
                {
                    submittedUtc = parsedTs.ToUniversalTime();
                }
            }

            var respondent = new QuestionnaireRespondent
            {
                Id = Guid.NewGuid(),
                QuestionnaireId = questionnaire.Id,
                RespondentCode = code,
                ExternalResponseId = externalRowId,
                ContributorLabel = string.IsNullOrWhiteSpace(request.ContributorLabel) ? null : request.ContributorLabel.Trim(),
                SubmittedTimestampUtc = submittedUtc ?? utcNow,
                SourceRowNumber = rIdx + 1,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
            if (!string.IsNullOrWhiteSpace(externalRowId))
            {
                existingByExtId[externalRowId] = respondent;
            }

            foreach (var (colIdx, question) in questionByColumnIndex)
            {
                var rawCell = colIdx < row.Count ? row[colIdx] : null;
                var rawTrimmed = string.IsNullOrWhiteSpace(rawCell) ? null : rawCell.Trim();
                if (rawTrimmed is not null && rawTrimmed.Length > QuestionnaireResponseValue.MaxValueLength)
                {
                    rawTrimmed = rawTrimmed[..QuestionnaireResponseValue.MaxValueLength];
                }

                var (cleaned, isMissing, warn) = QuestionnaireWorkbenchService.ValidateAndCleanValue(question, rawTrimmed, null);
                if (!string.IsNullOrWhiteSpace(warn)) warningCount++;

                var val = new QuestionnaireResponseValue
                {
                    Id = Guid.NewGuid(),
                    RespondentId = respondent.Id,
                    QuestionId = question.Id,
                    RawValue = rawTrimmed,
                    CleanedValue = cleaned,
                    IsMissing = isMissing,
                    ValidationWarning = warn,
                    UpdatedUtc = utcNow
                };
                respondent.Values.Add(val);
                db.QuestionnaireResponseValues.Add(val);
            }

            questionnaire.Respondents.Add(respondent);
            db.QuestionnaireRespondents.Add(respondent);
            importedRows++;
        }

        QuestionnaireWorkbenchService.FlagPotentialDuplicateRespondents(questionnaire);

        questionnaire.DatasetRevision++;
        questionnaire.OriginalSourceFileName ??= preview.OriginalFileName;
        questionnaire.OriginalSourceFileHash ??= preview.FileContentHash;
        questionnaire.SourceWorksheetName ??= preview.SelectedWorksheetName;
        questionnaire.UpdatedUtc = utcNow;

        var revision = new QuestionnaireDatasetRevision
        {
            Id = Guid.NewGuid(),
            QuestionnaireId = questionnaire.Id,
            RevisionNumber = questionnaire.DatasetRevision,
            SourceType = preview.SourceType,
            OriginalFileName = preview.OriginalFileName,
            FileContentHash = preview.FileContentHash,
            WorksheetName = preview.SelectedWorksheetName,
            ContributorLabel = string.IsNullOrWhiteSpace(request.ContributorLabel) ? null : request.ContributorLabel.Trim(),
            ImportedRowCount = importedRows,
            Summary = $"Imported {importedRows} respondent row(s) and {questionsCreated} new question(s) from {preview.OriginalFileName}" +
                      (string.IsNullOrWhiteSpace(request.ContributorLabel) ? string.Empty : $" (Contributor: {request.ContributorLabel.Trim()})") +
                      (duplicateIdSkipped > 0 ? $" [{duplicateIdSkipped} duplicate ID(s) skipped for review]" : string.Empty) + ".",
            CreatedUtc = utcNow
        };
        questionnaire.Revisions.Add(revision);
        db.QuestionnaireDatasetRevisions.Add(revision);

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

        memoryCache.InvalidateWorkspace(request.WorkspaceId);
        logger.LogInformation("Imported {Rows} rows ({Questions} new questions) into questionnaire {QuestionnaireId} from {File}",
            importedRows, questionsCreated, questionnaire.Id, preview.OriginalFileName);

        return new TabularImportOutcome(true, questionnaire.Id, questionsCreated, importedRows, warningCount, importWarnings, null);
    }

    private TabularImportPreviewResult InspectCore(
        string filePath,
        string? worksheetName,
        int? headerRowIndex,
        IReadOnlyList<QuestionnaireQuestionDto>? existingQuestions,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Fail("The selected spreadsheet or CSV file could not be found.");
        }

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is ".xlsm" or ".xlsb")
        {
            return Fail("Macro-enabled Excel workbooks (.xlsm/.xlsb) are blocked for security. Save a macro-free .xlsx or .csv copy first.");
        }

        if (ext is not (".xlsx" or ".csv"))
        {
            return Fail($"Unsupported file format '{ext}'. Please select a .xlsx Excel workbook or .csv file.");
        }

        var info = new FileInfo(filePath);
        if (info.Length == 0 || info.Length > MaxTabularFileBytes)
        {
            return Fail("The file is empty or exceeds the 25 MB safety limit.");
        }

        var sourceType = ext == ".xlsx" ? DatasetSourceType.ExcelImport : DatasetSourceType.CsvImport;
        string fileHash;
        using (var fs = File.OpenRead(filePath))
        {
            fileHash = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }

        var (rows, worksheets, selectedSheet, readError) = ReadTabularRows(filePath, worksheetName, cancellationToken);
        if (readError is not null)
        {
            return Fail(readError);
        }

        if (rows.Count == 0)
        {
            return Fail("The selected worksheet or CSV file contains no readable rows.");
        }

        var warnings = new List<string>();
        var detectedHeaderIdx = headerRowIndex.HasValue
            ? Math.Clamp(headerRowIndex.Value, 0, rows.Count - 1)
            : DetectHeaderRowIndex(rows);

        var headerRow = rows[detectedHeaderIdx];
        var maxCols = rows.Max(r => r.Count);
        var dataRows = rows.Skip(detectedHeaderIdx + 1).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();

        var seenHeaders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var columns = new List<TabularColumnSuggestionDto>(maxCols);

        for (var c = 0; c < maxCols; c++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rawHeader = c < headerRow.Count && !string.IsNullOrWhiteSpace(headerRow[c])
                ? headerRow[c].Trim()
                : $"Column {c + 1}";

            var count = seenHeaders.GetValueOrDefault(rawHeader) + 1;
            seenHeaders[rawHeader] = count;
            var isDuplicate = count > 1;
            var normalizedHeader = isDuplicate ? $"{rawHeader} ({count})" : rawHeader;
            if (isDuplicate)
            {
                warnings.Add($"Duplicate column header \"{rawHeader}\" detected; disambiguated as \"{normalizedHeader}\".");
            }

            var colValues = dataRows.Select(r => c < r.Count ? r[c]?.Trim() ?? string.Empty : string.Empty).ToList();
            var nonEmpty = colValues.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            var missingCount = colValues.Count - nonEmpty.Count;

            var isMetadataOrTs = IsLikelyTimestampOrMetadataHeader(rawHeader);
            var (suggestedType, distinctOptions) = InferColumnType(rawHeader, nonEmpty);

            Guid? matchedExistingId = existingQuestions?.FirstOrDefault(q =>
                q.QuestionText.Equals(rawHeader, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(q.OriginalColumnHeader) && q.OriginalColumnHeader.Equals(rawHeader, StringComparison.OrdinalIgnoreCase)))?.Id;

            columns.Add(new TabularColumnSuggestionDto(
                ColumnIndex: c,
                RawHeader: rawHeader,
                NormalizedHeader: normalizedHeader,
                IsDuplicateHeader: isDuplicate,
                IsMetadataOrTimestampColumn: isMetadataOrTs,
                SuggestedQuestionType: suggestedType,
                DetectedDistinctOptions: distinctOptions,
                SampleValues: nonEmpty.Take(5).ToList(),
                MissingValueCount: missingCount,
                SuggestedExistingQuestionId: matchedExistingId));
        }

        var previewRows = dataRows
            .Take(PreviewRowLimit)
            .Select(r => (IReadOnlyList<string>)Enumerable.Range(0, maxCols).Select(i => i < r.Count ? r[i] : string.Empty).ToList())
            .ToList();

        return new TabularImportPreviewResult(
            Succeeded: true,
            SourceFilePath: filePath,
            OriginalFileName: info.Name,
            FileContentHash: fileHash,
            SourceType: sourceType,
            AvailableWorksheets: worksheets,
            SelectedWorksheetName: selectedSheet,
            SelectedHeaderRowIndex: detectedHeaderIdx,
            TotalDataRowCount: dataRows.Count,
            Columns: columns,
            PreviewRows: previewRows,
            Warnings: warnings,
            ErrorMessage: null);
    }

    private (List<List<string>> Rows, IReadOnlyList<string> Worksheets, string? SelectedSheet, string? Error)
        ReadTabularRows(string filePath, string? requestedWorksheet, CancellationToken ct)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".csv")
        {
            try
            {
                var text = File.ReadAllText(filePath, Encoding.UTF8);
                var rows = ParseCsv(text, ct);
                return (rows, ["CSV"], "CSV", null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "CSV parsing failed for {File}", filePath);
                return ([], [], null, $"Could not read CSV file: {ex.Message}");
            }
        }

        // Safe Open XML .xlsx reader (rejects embedded VBA macros, never evaluates formulas).
        try
        {
            using (var zip = ZipFile.OpenRead(filePath))
            {
                if (zip.Entries.Any(e => e.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
                {
                    return ([], [], null, "Macro content (vbaProject.bin) was detected in this Excel file and rejected for security.");
                }
            }

            using var doc = SpreadsheetDocument.Open(filePath, isEditable: false);
            var wbPart = doc.WorkbookPart;
            if (wbPart?.Workbook?.Sheets is null)
            {
                return ([], [], null, "The Excel workbook contains no readable worksheets.");
            }

            var sheets = wbPart.Workbook.Sheets.Elements<Sheet>().Where(s => !string.IsNullOrWhiteSpace(s.Name?.Value)).ToList();
            if (sheets.Count == 0)
            {
                return ([], [], null, "The Excel workbook contains no worksheets.");
            }

            var sheetNames = sheets.Select(s => s.Name!.Value!).ToList();
            var targetSheet = !string.IsNullOrWhiteSpace(requestedWorksheet)
                ? sheets.FirstOrDefault(s => string.Equals(s.Name!.Value, requestedWorksheet, StringComparison.OrdinalIgnoreCase)) ?? sheets[0]
                : sheets[0];

            var wsPart = (WorksheetPart)wbPart.GetPartById(targetSheet.Id!.Value!);
            var sharedStrings = wbPart.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>()
                .Select(i => i.InnerText).ToList() ?? [];

            var rows = new List<List<string>>();
            var sheetData = wsPart.Worksheet?.GetFirstChild<SheetData>();
            if (sheetData is not null)
            {
                foreach (var row in sheetData.Elements<Row>())
                {
                    ct.ThrowIfCancellationRequested();
                    var rowValues = new List<string>();
                    foreach (var cell in row.Elements<Cell>())
                    {
                        var colIdx = GetColumnIndexFromCellReference(cell.CellReference?.Value, rowValues.Count);
                        while (rowValues.Count < colIdx) rowValues.Add(string.Empty);
                        rowValues.Add(ReadCellTextSafely(cell, sharedStrings));
                    }
                    rows.Add(rowValues);
                }
            }

            return (rows, sheetNames, targetSheet.Name!.Value, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Excel (.xlsx) parsing failed for {File}", filePath);
            return ([], [], null, $"Could not parse Excel (.xlsx) workbook: {ex.Message}");
        }
    }

    /// <summary>RFC 4180 CSV parser supporting quoted fields, escaped quotes, embedded commas, multiline cells, and Unicode.</summary>
    public static List<List<string>> ParseCsv(string content, CancellationToken ct = default)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var currentField = new StringBuilder();
        var inQuotes = false;

        // Strip UTF-8 BOM if present.
        var startIdx = content.Length > 0 && content[0] == '\uFEFF' ? 1 : 0;

        for (var i = startIdx; i < content.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var ch = content[i];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    currentField.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == ',')
                {
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < content.Length && content[i + 1] == '\n') i++;
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    if (currentRow.Any(c => !string.IsNullOrWhiteSpace(c)))
                    {
                        rows.Add(currentRow);
                    }
                    currentRow = [];
                }
                else
                {
                    currentField.Append(ch);
                }
            }
        }

        if (currentField.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentField.ToString());
            if (currentRow.Any(c => !string.IsNullOrWhiteSpace(c)))
            {
                rows.Add(currentRow);
            }
        }

        return rows;
    }

    private static string ReadCellTextSafely(Cell cell, List<string> sharedStrings)
    {
        // Only read stored/cached literal text; NEVER evaluate formulas!
        if (cell.DataType?.Value == CellValues.InlineString)
        {
            return cell.InlineString?.InnerText ?? string.Empty;
        }

        var raw = cell.CellValue?.InnerText;
        if (string.IsNullOrEmpty(raw)) return string.Empty;

        if (cell.DataType?.Value == CellValues.SharedString &&
            int.TryParse(raw, out var idx) && idx >= 0 && idx < sharedStrings.Count)
        {
            return sharedStrings[idx];
        }

        if (cell.DataType?.Value == CellValues.Boolean)
        {
            return raw == "1" ? "Yes" : "No";
        }

        return raw;
    }

    private static int GetColumnIndexFromCellReference(string? cellRef, int fallbackIndex)
    {
        if (string.IsNullOrWhiteSpace(cellRef)) return fallbackIndex;
        var colIndex = 0;
        var hasLetters = false;
        foreach (var ch in cellRef)
        {
            if (char.IsLetter(ch))
            {
                hasLetters = true;
                colIndex = (colIndex * 26) + (char.ToUpperInvariant(ch) - 'A' + 1);
            }
            else break;
        }
        return hasLetters ? colIndex - 1 : fallbackIndex;
    }

    private static int DetectHeaderRowIndex(List<List<string>> rows)
    {
        var limit = Math.Min(rows.Count, 5);
        for (var i = 0; i < limit; i++)
        {
            var nonEmpty = rows[i].Count(c => !string.IsNullOrWhiteSpace(c));
            if (nonEmpty >= 2) return i;
        }
        return 0;
    }

    private static bool IsLikelyTimestampOrMetadataHeader(string header)
    {
        var lower = header.Trim().ToLowerInvariant();
        return lower is "timestamp" or "submitted at" or "submission time" or "date submitted" or "response id" or "respondent id";
    }

    private static (QuestionnaireQuestionType Type, IReadOnlyList<string> Options) InferColumnType(string header, List<string> nonEmpty)
    {
        if (nonEmpty.Count == 0) return (QuestionnaireQuestionType.OpenEndedText, []);

        var distinct = nonEmpty.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (distinct.All(v => v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("no", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase)))
        {
            return (QuestionnaireQuestionType.YesNo, ["Yes", "No"]);
        }

        if (nonEmpty.All(v => double.TryParse(v, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _)))
        {
            var ints = nonEmpty.Select(v => int.TryParse(v, out var n) ? (int?)n : null).ToList();
            if (ints.All(n => n.HasValue && n.Value is >= 1 and <= 5) && distinct.Count <= 5 &&
                (header.Contains("rate", StringComparison.OrdinalIgnoreCase) || header.Contains("satisf", StringComparison.OrdinalIgnoreCase) || header.Contains("agree", StringComparison.OrdinalIgnoreCase) || header.Contains("likert", StringComparison.OrdinalIgnoreCase)))
            {
                return (QuestionnaireQuestionType.LikertScale, ["1", "2", "3", "4", "5"]);
            }
            return (QuestionnaireQuestionType.Numeric, []);
        }

        if (nonEmpty.All(v => DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
        {
            return (QuestionnaireQuestionType.Date, []);
        }

        if (nonEmpty.Any(v => v.Contains(';', StringComparison.Ordinal)) && distinct.Count <= 20)
        {
            var multiOpts = nonEmpty
                .SelectMany(v => v.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(15)
                .ToList();
            if (multiOpts.Count is >= 2 and <= 15)
            {
                return (QuestionnaireQuestionType.MultipleChoice, multiOpts);
            }
        }

        if (distinct.Count is >= 2 and <= 8 && distinct.All(v => v.Length <= 60) && nonEmpty.Count >= 2)
        {
            return (QuestionnaireQuestionType.SingleChoice, distinct);
        }

        return (QuestionnaireQuestionType.OpenEndedText, []);
    }

    private static TabularImportPreviewResult Fail(string error) =>
        new(false, null, null, null, DatasetSourceType.CsvImport, [], null, 0, 0, [], [], [], error);
}
