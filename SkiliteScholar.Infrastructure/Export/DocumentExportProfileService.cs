using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Manages workspace-scoped cover page, preliminary page, and document formatting profiles.
/// Optionally prefills metadata from the researcher's local Academic Profile and Research Starter
/// without exposing private profile data to external AI services or modifying the imported template.
/// </summary>
public sealed class DocumentExportProfileService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    TimeProvider timeProvider) : IDocumentExportProfileService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static readonly IReadOnlyList<InstitutionalFormattingPresetDto> Presets =
    [
        new(
            "Standard University Thesis (A4)",
            "A4 Portrait, Times New Roman 12pt, 1.5 line spacing, 1.25\" binding left margin.",
            PaperSizeKind.A4, 1.0, 1.0, 1.25, 1.0, "Times New Roman", 12.0, 1.5, 6.0, 0.0),
        new(
            "Bound Dissertation Wide Margin (A4)",
            "A4 Portrait, Times New Roman 12pt, 1.5 line spacing, 1.5\" left binding margin.",
            PaperSizeKind.A4, 1.0, 1.0, 1.5, 1.0, "Times New Roman", 12.0, 1.5, 6.0, 0.0),
        new(
            "APA 7th Edition Manuscript (Letter)",
            "US Letter Portrait, Times New Roman 12pt, double-spaced (2.0), 1.0\" all margins, 0.5\" first-line indent.",
            PaperSizeKind.Letter, 1.0, 1.0, 1.0, 1.0, "Times New Roman", 12.0, 2.0, 0.0, 0.5),
        new(
            "IEEE Technical Report (A4)",
            "A4 Portrait, Helvetica/Arial 10.5pt, 1.15 line spacing, 0.85\" margins.",
            PaperSizeKind.A4, 0.85, 0.85, 0.85, 0.85, "Arial", 10.5, 1.15, 4.0, 0.0)
    ];

    public IReadOnlyList<InstitutionalFormattingPresetDto> GetInstitutionalPresets() => Presets;

    public async Task<DocumentExportProfileDto> GetOrInitializeProfileAsync(Guid workspaceId, CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var existing = await db.DocumentExportProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.WorkspaceId == workspaceId, ct)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            return Map(existing);
        }

        // Prefill from workspace, Research Starter, active Template, and local Researcher Profile
        var ws = await db.Workspaces.AsNoTracking().FirstAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false);
        var starter = await db.ResearchStarters.AsNoTracking().FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId, ct).ConfigureAwait(false);
        var tpl = await db.ResearchTemplates.AsNoTracking()
            .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active, ct)
            .ConfigureAwait(false);
        var profile = await db.ResearcherProfiles.AsNoTracking()
            .FirstOrDefaultAsync(r => r.ResearcherId == ws.OwnerResearcherId, ct)
            .ConfigureAwait(false);

        var now = timeProvider.GetUtcNow();
        var entity = new DocumentExportProfile
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            InstitutionName = profile?.Institution ?? string.Empty,
            Faculty = profile?.Faculty ?? string.Empty,
            Department = profile?.Department ?? string.Empty,
            Programme = profile?.ProgrammeOfStudy ?? string.Empty,
            ResearchTitle = !string.IsNullOrWhiteSpace(starter?.ProjectTitle) ? starter.ProjectTitle : ws.Title,
            StudentName = profile?.FullName ?? string.Empty,
            IndexNumber = profile?.StudentIndexNumber ?? string.Empty,
            SupervisorName = profile?.SupervisorName ?? string.Empty,
            AcademicYear = profile?.AcademicYear ?? $"{now.Year}/{now.Year + 1}",
            Qualification = profile?.AcademicLevel?.ToString() ?? "BSc Software Engineering",
            SubmissionDate = now.ToString("MMMM yyyy"),
            PaperSize = PaperSizeKind.A4,
            Orientation = PageOrientationKind.Portrait,
            MarginTopInches = 1.0,
            MarginBottomInches = 1.0,
            MarginLeftInches = 1.25,
            MarginRightInches = 1.0,
            FontFamily = !string.IsNullOrWhiteSpace(tpl?.Formatting.FontFamily) ? tpl.Formatting.FontFamily : "Times New Roman",
            BodyFontSizePt = tpl is not null && tpl.Formatting.BodyFontSizePt > 0 ? tpl.Formatting.BodyFontSizePt : 12.0,
            LineSpacing = tpl is not null && tpl.Formatting.LineSpacing > 0 ? tpl.Formatting.LineSpacing : 1.5,
            ParagraphSpacingAfterPt = 6.0,
            FirstLineIndentInches = 0.0,
            HeadingDepthForToc = 3,
            FormattingSource = tpl is not null ? FormattingSourceKind.TemplateExtracted : FormattingSourceKind.InstitutionalPreset,
            PresetName = tpl is not null ? $"Extracted from {tpl.Name}" : Presets[0].Name,
            DeclarationText = "I hereby declare that this project work is the result of my own original research and that no part of it has been presented for another degree in this university or elsewhere.",
            AcknowledgementsText = "I express my sincere gratitude to my academic supervisor, faculty members, and colleagues for their guidance and support throughout this research.",
            AbstractText = starter?.ProjectDescription ?? string.Empty,
            AbbreviationsJson = "[]",
            CreatedUtc = now,
            UpdatedUtc = now
        };

        db.DocumentExportProfiles.Add(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Map(entity);
    }

    public async Task<DocumentExportProfileDto> SaveProfileAsync(DocumentExportProfileDto dto, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        await AuthorizeWorkspaceAsync(dto.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var entity = await db.DocumentExportProfiles
            .FirstOrDefaultAsync(p => p.WorkspaceId == dto.WorkspaceId, ct)
            .ConfigureAwait(false);

        var now = timeProvider.GetUtcNow();
        if (entity is null)
        {
            entity = new DocumentExportProfile { Id = Guid.NewGuid(), WorkspaceId = dto.WorkspaceId, CreatedUtc = now };
            db.DocumentExportProfiles.Add(entity);
        }

        entity.InstitutionName = dto.InstitutionName?.Trim() ?? string.Empty;
        entity.InstitutionLogoRelativePath = dto.InstitutionLogoRelativePath?.Trim() ?? string.Empty;
        entity.Faculty = dto.Faculty?.Trim() ?? string.Empty;
        entity.Department = dto.Department?.Trim() ?? string.Empty;
        entity.Programme = dto.Programme?.Trim() ?? string.Empty;
        entity.ResearchTitle = dto.ResearchTitle?.Trim() ?? string.Empty;
        entity.StudentName = dto.StudentName?.Trim() ?? string.Empty;
        entity.IndexNumber = dto.IndexNumber?.Trim() ?? string.Empty;
        entity.SupervisorName = dto.SupervisorName?.Trim() ?? string.Empty;
        entity.AcademicYear = dto.AcademicYear?.Trim() ?? string.Empty;
        entity.Qualification = dto.Qualification?.Trim() ?? string.Empty;
        entity.SubmissionDate = dto.SubmissionDate?.Trim() ?? string.Empty;

        entity.PaperSize = dto.PaperSize;
        entity.Orientation = dto.Orientation;
        entity.MarginTopInches = Math.Clamp(dto.MarginTopInches, 0.4, 2.5);
        entity.MarginBottomInches = Math.Clamp(dto.MarginBottomInches, 0.4, 2.5);
        entity.MarginLeftInches = Math.Clamp(dto.MarginLeftInches, 0.4, 2.5);
        entity.MarginRightInches = Math.Clamp(dto.MarginRightInches, 0.4, 2.5);
        entity.FontFamily = string.IsNullOrWhiteSpace(dto.FontFamily) ? "Times New Roman" : dto.FontFamily.Trim();
        entity.BodyFontSizePt = Math.Clamp(dto.BodyFontSizePt, 9.0, 16.0);
        entity.LineSpacing = Math.Clamp(dto.LineSpacing, 1.0, 2.5);
        entity.ParagraphSpacingAfterPt = Math.Clamp(dto.ParagraphSpacingAfterPt, 0.0, 24.0);
        entity.FirstLineIndentInches = Math.Clamp(dto.FirstLineIndentInches, 0.0, 1.0);
        entity.HeadingDepthForToc = Math.Clamp(dto.HeadingDepthForToc, 1, 4);
        entity.FormattingSource = dto.FormattingSource;
        entity.PresetName = dto.PresetName?.Trim() ?? string.Empty;

        entity.PreliminaryStartPage = Math.Max(1, dto.PreliminaryStartPage);
        entity.MainStartPage = Math.Max(1, dto.MainStartPage);
        entity.HeaderText = dto.HeaderText?.Trim() ?? string.Empty;
        entity.FooterText = dto.FooterText?.Trim() ?? string.Empty;
        entity.ShowPageBorder = dto.ShowPageBorder;
        entity.ChapterPageBreaks = dto.ChapterPageBreaks;

        entity.IncludeCoverPage = dto.IncludeCoverPage;
        entity.IncludeTitlePage = dto.IncludeTitlePage;
        entity.IncludeDeclaration = dto.IncludeDeclaration;
        entity.IncludeCertification = dto.IncludeCertification;
        entity.IncludeDedication = dto.IncludeDedication;
        entity.IncludeAcknowledgements = dto.IncludeAcknowledgements;
        entity.IncludeAbstract = dto.IncludeAbstract;
        entity.IncludeTableOfContents = dto.IncludeTableOfContents;
        entity.IncludeListOfFigures = dto.IncludeListOfFigures;
        entity.IncludeListOfTables = dto.IncludeListOfTables;
        entity.IncludeListOfAbbreviations = dto.IncludeListOfAbbreviations;
        entity.IncludeReferences = dto.IncludeReferences;
        entity.IncludeAppendices = dto.IncludeAppendices;
        entity.IncludeDraftWatermark = dto.IncludeDraftWatermark;

        entity.DeclarationText = dto.DeclarationText ?? string.Empty;
        entity.CertificationText = dto.CertificationText ?? string.Empty;
        entity.DedicationText = dto.DedicationText ?? string.Empty;
        entity.AcknowledgementsText = dto.AcknowledgementsText ?? string.Empty;
        entity.AbstractText = dto.AbstractText ?? string.Empty;
        entity.AbbreviationsJson = JsonSerializer.Serialize(dto.Abbreviations ?? [], JsonOpts);
        entity.UpdatedUtc = now;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return Map(entity);
    }

    public async Task<DocumentExportProfileDto> ApplyPresetAsync(Guid workspaceId, string presetName, CancellationToken ct = default)
    {
        var preset = Presets.FirstOrDefault(p => string.Equals(p.Name, presetName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Institutional formatting preset '{presetName}' was not found.");

        var current = await GetOrInitializeProfileAsync(workspaceId, ct).ConfigureAwait(false);
        var updated = current with
        {
            PaperSize = preset.PaperSize,
            MarginTopInches = preset.MarginTopInches,
            MarginBottomInches = preset.MarginBottomInches,
            MarginLeftInches = preset.MarginLeftInches,
            MarginRightInches = preset.MarginRightInches,
            FontFamily = preset.FontFamily,
            BodyFontSizePt = preset.BodyFontSizePt,
            LineSpacing = preset.LineSpacing,
            ParagraphSpacingAfterPt = preset.ParagraphSpacingAfterPt,
            FirstLineIndentInches = preset.FirstLineIndentInches,
            FormattingSource = FormattingSourceKind.InstitutionalPreset,
            PresetName = preset.Name
        };

        return await SaveProfileAsync(updated, ct).ConfigureAwait(false);
    }

    private static DocumentExportProfileDto Map(DocumentExportProfile e)
    {
        List<AbbreviationEntryDto> abbrs;
        try { abbrs = JsonSerializer.Deserialize<List<AbbreviationEntryDto>>(e.AbbreviationsJson, JsonOpts) ?? []; }
        catch { abbrs = []; }

        return new DocumentExportProfileDto(
            e.Id, e.WorkspaceId,
            e.InstitutionName, e.InstitutionLogoRelativePath, e.Faculty, e.Department, e.Programme,
            e.ResearchTitle, e.StudentName, e.IndexNumber, e.SupervisorName, e.AcademicYear, e.Qualification, e.SubmissionDate,
            e.PaperSize, e.Orientation, e.MarginTopInches, e.MarginBottomInches, e.MarginLeftInches, e.MarginRightInches,
            e.FontFamily, e.BodyFontSizePt, e.LineSpacing, e.ParagraphSpacingAfterPt, e.FirstLineIndentInches,
            e.HeadingDepthForToc, e.FormattingSource, e.PresetName,
            e.PreliminaryStartPage, e.MainStartPage, e.HeaderText, e.FooterText, e.ShowPageBorder, e.ChapterPageBreaks,
            e.IncludeCoverPage, e.IncludeTitlePage, e.IncludeDeclaration, e.IncludeCertification, e.IncludeDedication,
            e.IncludeAcknowledgements, e.IncludeAbstract, e.IncludeTableOfContents, e.IncludeListOfFigures, e.IncludeListOfTables,
            e.IncludeListOfAbbreviations, e.IncludeReferences, e.IncludeAppendices, e.IncludeDraftWatermark,
            e.DeclarationText, e.CertificationText, e.DedicationText, e.AcknowledgementsText, e.AbstractText,
            abbrs, e.UpdatedUtc);
    }

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
            throw new UnauthorizedAccessException("An active unlocked session is required.");
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");
        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");
        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
            throw new InvalidOperationException("Archived workspaces are read-only.");
    }
}
