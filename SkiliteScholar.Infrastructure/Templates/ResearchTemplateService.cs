using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Templates;

/// <summary>
/// Manages workspace-scoped research templates (built-in copies, imported DOCX, and manual),
/// enforcing single-active-template transactions, hierarchy validation, revisions, ownership checks,
/// safe original DOCX storage, and cache invalidation.
/// </summary>
public sealed class ResearchTemplateService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IWorkspaceStorageService workspaceStorageService,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider,
    ILogger<ResearchTemplateService> logger) : IResearchTemplateService
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _workspaceLocks = new();

    public async Task<IReadOnlyList<ResearchTemplateSummaryDto>> ListForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var cacheKey = $"templates:list:{workspaceId:N}";

        var list = await memoryCache.GetOrCreateAsync(
            cacheKey,
            async ct =>
            {
                await using var context = await contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                var templates = await context.ResearchTemplates
                    .AsNoTracking()
                    .Where(t => t.WorkspaceId == workspaceId)
                    .Select(t => new ResearchTemplateSummaryDto(
                        t.Id, t.WorkspaceId, t.Name, t.Description, t.Origin, t.Status,
                        t.OriginalFileName, t.Sections.Count, t.Revision,
                        t.CreatedUtc, t.UpdatedUtc, t.ActivatedUtc))
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                // Sort after materialization because EF Core cannot translate enum equality
                // comparisons on a projected positional record constructor.
                var ordered = templates
                    .OrderByDescending(t => t.Status == TemplateStatus.Active)
                    .ThenByDescending(t => t.UpdatedUtc)
                    .ToList();

                return (IReadOnlyList<ResearchTemplateSummaryDto>)ordered;
            },
            new MemoryCacheEntryOptions { ResearcherId = researcherId, WorkspaceId = workspaceId, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10), Size = 2 },
            cancellationToken).ConfigureAwait(false);

        EnsureStillSameResearcher(researcherId);
        return list;
    }

    public async Task<ResearchTemplateDto?> GetByIdAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var workspace = await context.Workspaces.AsNoTracking().SingleAsync(w => w.Id == workspaceId, cancellationToken).ConfigureAwait(false);
        var entity = await LoadGraphAsync(context, workspaceId, templateId, asNoTracking: true, cancellationToken).ConfigureAwait(false);

        EnsureStillSameResearcher(researcherId);
        return entity is null ? null : ToDto(entity, workspace.Status == WorkspaceStatus.Archived);
    }

    public async Task<ResearchTemplateDto?> GetActiveForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var workspace = await context.Workspaces.AsNoTracking().SingleAsync(w => w.Id == workspaceId, cancellationToken).ConfigureAwait(false);
        var activeId = await context.ResearchTemplates
            .AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active)
            .Select(t => (Guid?)t.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!activeId.HasValue)
        {
            return null;
        }

        var entity = await LoadGraphAsync(context, workspaceId, activeId.Value, asNoTracking: true, cancellationToken).ConfigureAwait(false);
        EnsureStillSameResearcher(researcherId);
        return entity is null ? null : ToDto(entity, workspace.Status == WorkspaceStatus.Archived);
    }

    public async Task<ResearchTemplateDto> CreateFromBuiltInAsync(Guid workspaceId, bool activateImmediately = false, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var gate = _workspaceLocks.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var workspace = await context.Workspaces
                .AsNoTracking()
                .Where(w => w.Id == workspaceId)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false) ?? throw new UnauthorizedAccessException("Workspace unavailable.");

            var template = workspace.ResearchDiscipline == Domain.Workspaces.ResearchDiscipline.SoftwareDevelopment
                ? BuiltInSoftwareTemplateFactory.CreateWorkspaceCopy(workspaceId, utcNow, workspace.DocumentType)
                : BuiltInAcademicTemplateFactory.CreateWorkspaceCopy(workspaceId, utcNow, workspace.DocumentType);
            await using var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            if (activateImmediately)
            {
                await DeactivateCurrentActiveAsync(context, workspaceId, utcNow, cancellationToken).ConfigureAwait(false);
                template.Status = TemplateStatus.Active;
                template.ActivatedUtc = utcNow;
            }

            context.ResearchTemplates.Add(template);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            InvalidateTemplateCaches(researcherId, workspaceId);
            logger.LogInformation("Created built-in template copy {TemplateId} for workspace {WorkspaceId}", template.Id, workspaceId);
            return ToDto(template, isWorkspaceArchived: false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ResearchTemplateDto> CreateManualDraftAsync(Guid workspaceId, string name, string? description, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Template name is required.", nameof(name));
        }

        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var templateId = Guid.NewGuid();

        var template = new ResearchTemplate
        {
            Id = templateId,
            WorkspaceId = workspaceId,
            Name = Clean(name, ResearchTemplate.MaxNameLength)!,
            Description = Clean(description, ResearchTemplate.MaxDescriptionLength),
            Origin = TemplateOrigin.Manual,
            Status = TemplateStatus.Draft,
            Revision = 1,
            ConcurrencyVersion = 1,
            Formatting = TemplateFormattingOptions.CreateDefault(),
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        template.Revisions.Add(new TemplateRevision
        {
            Id = Guid.NewGuid(),
            ResearchTemplateId = templateId,
            RevisionNumber = 1,
            Summary = "Created manual research template draft.",
            SectionCount = 0,
            CreatedUtc = utcNow
        });

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.ResearchTemplates.Add(template);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        InvalidateTemplateCaches(researcherId, workspaceId);
        return ToDto(template, isWorkspaceArchived: false);
    }

    public async Task<ResearchTemplateDto> SaveImportedTemplateAsync(Guid workspaceId, CommitDocxImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.TemplateName))
        {
            throw new ArgumentException("Template name is required.", nameof(request));
        }

        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var gate = _workspaceLocks.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? copiedFilePath = null;
        try
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var templateId = Guid.NewGuid();
            string? storedFileName = null;
            string? fileHash = null;
            string? originalFileName = null;

            // Safely store the unmodified original PDF or DOCX inside Workspaces\{ResearcherId}\{WorkspaceId}\Templates\.
            var resolvedOrigin = request.Origin is TemplateOrigin.ImportedPdf or TemplateOrigin.ImportedDocx
                ? request.Origin
                : TemplateOrigin.ImportedDocx;

            if (!string.IsNullOrWhiteSpace(request.SourceFilePath) && File.Exists(request.SourceFilePath))
            {
                var ext = Path.GetExtension(request.SourceFilePath).ToLowerInvariant();
                if (ext is not (".docx" or ".pdf"))
                {
                    throw new InvalidOperationException($"Unsupported institutional template file extension \"{ext}\". Only .pdf and .docx are allowed.");
                }

                resolvedOrigin = ext == ".pdf" ? TemplateOrigin.ImportedPdf : TemplateOrigin.ImportedDocx;

                var wsRoot = await workspaceStorageService.EnsureWorkspaceDirectoriesAsync(researcherId, workspaceId, cancellationToken).ConfigureAwait(false);
                var templatesDir = Path.Combine(wsRoot, "Templates");
                Directory.CreateDirectory(templatesDir);

                originalFileName = Path.GetFileName(request.SourceFilePath);
                storedFileName = $"tpl-{templateId:N}{ext}";
                copiedFilePath = Path.Combine(templatesDir, storedFileName);
                DiskCachePathValidator.ValidatePathWithinRoot(wsRoot, copiedFilePath);

                var bytes = await File.ReadAllBytesAsync(request.SourceFilePath, cancellationToken).ConfigureAwait(false);
                fileHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                await File.WriteAllBytesAsync(copiedFilePath, bytes, cancellationToken).ConfigureAwait(false);
            }

            var template = new ResearchTemplate
            {
                Id = templateId,
                WorkspaceId = workspaceId,
                Name = Clean(request.TemplateName, ResearchTemplate.MaxNameLength)!,
                Description = Clean(request.Description, ResearchTemplate.MaxDescriptionLength),
                Origin = resolvedOrigin,
                Status = TemplateStatus.Draft,
                OriginalFileName = originalFileName,
                StoredFileName = storedFileName,
                FileContentHash = fileHash,
                ImportWarningsSummary = request.Warnings.Count == 0 ? null : Clean(string.Join(" | ", request.Warnings), 2000),
                Revision = 1,
                ConcurrencyVersion = 1,
                Formatting = FromFormattingDto(request.Formatting),
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };

            var selectedHeadings = request.ApprovedHeadings.Where(h => h.IsSelected && !string.IsNullOrWhiteSpace(h.Title)).ToList();
            var idMap = selectedHeadings.ToDictionary(h => h.TempId, _ => Guid.NewGuid());
            var orderByParent = new Dictionary<Guid, int>();

            foreach (var h in selectedHeadings)
            {
                var parentId = h.ParentTempId.HasValue && idMap.TryGetValue(h.ParentTempId.Value, out var mappedParent)
                    ? (Guid?)mappedParent
                    : null;

                var parentKey = parentId ?? Guid.Empty;
                var order = orderByParent.TryGetValue(parentKey, out var nextOrder) ? nextOrder : 0;
                orderByParent[parentKey] = order + 1;

                var isNumbered = h.Classification is not (SectionClassification.PreliminaryPage or SectionClassification.References);
                var guidance = new TemplateSectionGuidance();
                if (h.IncludeInstruction && !string.IsNullOrWhiteSpace(h.CandidateInstruction))
                {
                    guidance.AdditionalInstructions = Clean(h.CandidateInstruction, 2000);
                }

                template.Sections.Add(new ResearchTemplateSection
                {
                    Id = idMap[h.TempId],
                    ResearchTemplateId = templateId,
                    ParentSectionId = parentId,
                    Title = Clean(h.Title, ResearchTemplateSection.MaxTitleLength)!,
                    Classification = h.Classification,
                    DisplayOrder = order,
                    IsNumbered = isNumbered,
                    Guidance = guidance,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                });
            }

            TemplateHierarchyEngine.ValidateHierarchy(template.Sections.ToList());

            var formatLabel = resolvedOrigin == TemplateOrigin.ImportedPdf ? "PDF" : "DOCX";
            template.Revisions.Add(new TemplateRevision
            {
                Id = Guid.NewGuid(),
                ResearchTemplateId = templateId,
                RevisionNumber = 1,
                Summary = $"Imported institutional {formatLabel} template ({originalFileName ?? "file"}).",
                SectionCount = template.Sections.Count,
                CreatedUtc = utcNow
            });

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            if (request.ActivateImmediately)
            {
                await DeactivateCurrentActiveAsync(context, workspaceId, utcNow, cancellationToken).ConfigureAwait(false);
                template.Status = TemplateStatus.Active;
                template.ActivatedUtc = utcNow;
            }

            context.ResearchTemplates.Add(template);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            InvalidateTemplateCaches(researcherId, workspaceId);
            logger.LogInformation("Saved imported DOCX template {TemplateId} ({Sections} sections) for workspace {WorkspaceId}",
                templateId, template.Sections.Count, workspaceId);
            return ToDto(template, isWorkspaceArchived: false);
        }
        catch
        {
            if (copiedFilePath is not null && File.Exists(copiedFilePath))
            {
                try { File.Delete(copiedFilePath); } catch (IOException) { }
            }

            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ResearchTemplateDto> SaveTemplateAsync(
        Guid workspaceId,
        Guid templateId,
        SaveResearchTemplateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("Template name is required.", nameof(request));
        }

        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var gate = _workspaceLocks.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var template = await LoadGraphAsync(context, workspaceId, templateId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Template not found or does not belong to this workspace.");

            if (template.Status == TemplateStatus.Archived)
            {
                throw new InvalidOperationException("Archived templates are read-only. Restore the template to Draft before editing.");
            }

            if (request.ExpectedConcurrencyVersion > 0 && template.ConcurrencyVersion != request.ExpectedConcurrencyVersion)
            {
                throw new TemplateConcurrencyException("This template was updated by another operation. Reload before saving.");
            }

            template.Name = Clean(request.Name, ResearchTemplate.MaxNameLength)!;
            template.Description = Clean(request.Description, ResearchTemplate.MaxDescriptionLength);
            ApplyFormatting(template.Formatting, request.Formatting);

            SyncSections(context, template, request.Sections, utcNow);
            TemplateHierarchyEngine.ValidateHierarchy(template.Sections.ToList());

            template.Revision++;
            template.ConcurrencyVersion++;
            template.UpdatedUtc = utcNow;

            var rev = new TemplateRevision
            {
                Id = Guid.NewGuid(),
                ResearchTemplateId = template.Id,
                RevisionNumber = template.Revision,
                Summary = Clean(request.RevisionSummary, 400) ?? $"Saved revision {template.Revision}.",
                SectionCount = template.Sections.Count,
                CreatedUtc = utcNow
            };
            template.Revisions.Add(rev);
            context.TemplateRevisions.Add(rev);

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            EnsureStillSameResearcher(researcherId);
            InvalidateTemplateCaches(researcherId, workspaceId);
            return ToDto(template, isWorkspaceArchived: false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ResearchTemplateDto> DuplicateTemplateAsync(Guid workspaceId, Guid templateId, string? newName = null, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var source = await LoadGraphAsync(context, workspaceId, templateId, asNoTracking: true, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Template not found in this workspace.");

        var copyId = Guid.NewGuid();
        var copy = new ResearchTemplate
        {
            Id = copyId,
            WorkspaceId = workspaceId,
            Name = Clean(newName ?? $"{source.Name} (Copy)", ResearchTemplate.MaxNameLength)!,
            Description = source.Description,
            Origin = source.Origin,
            Status = TemplateStatus.Draft,
            Revision = 1,
            ConcurrencyVersion = 1,
            Formatting = FromFormattingDto(ToFormattingDto(source.Formatting)),
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        var secIdMap = source.Sections.ToDictionary(s => s.Id, _ => Guid.NewGuid());
        foreach (var sec in source.Sections)
        {
            var newSecId = secIdMap[sec.Id];
            var newSec = new ResearchTemplateSection
            {
                Id = newSecId,
                ResearchTemplateId = copyId,
                ParentSectionId = sec.ParentSectionId.HasValue ? secIdMap[sec.ParentSectionId.Value] : null,
                Title = sec.Title,
                Classification = sec.Classification,
                DisplayOrder = sec.DisplayOrder,
                NestingLevel = sec.NestingLevel,
                IsOptional = sec.IsOptional,
                IsNumbered = sec.IsNumbered,
                CustomNumberingPrefix = sec.CustomNumberingPrefix,
                Guidance = FromGuidanceDto(ToGuidanceDto(sec.Guidance)),
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };

            foreach (var cf in sec.CustomFields)
            {
                var newCfId = Guid.NewGuid();
                var newCf = new SectionCustomField
                {
                    Id = newCfId,
                    TemplateSectionId = newSecId,
                    Name = cf.Name,
                    NormalizedName = cf.NormalizedName,
                    Description = cf.Description,
                    FieldType = cf.FieldType,
                    SerializedValue = cf.SerializedValue,
                    DefaultValue = cf.DefaultValue,
                    IsRequired = cf.IsRequired,
                    IncludeInAiContext = cf.IncludeInAiContext,
                    DisplayOrder = cf.DisplayOrder,
                    Status = cf.Status,
                    MappedStarterFieldId = cf.MappedStarterFieldId,
                    MappedStarterPropertyName = cf.MappedStarterPropertyName,
                    OverrideMappedValue = cf.OverrideMappedValue,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                foreach (var opt in cf.Options)
                {
                    newCf.Options.Add(new SectionCustomFieldOption
                    {
                        Id = Guid.NewGuid(),
                        SectionCustomFieldId = newCfId,
                        Label = opt.Label,
                        DisplayOrder = opt.DisplayOrder
                    });
                }

                newSec.CustomFields.Add(newCf);
            }

            copy.Sections.Add(newSec);
        }

        copy.Revisions.Add(new TemplateRevision
        {
            Id = Guid.NewGuid(),
            ResearchTemplateId = copyId,
            RevisionNumber = 1,
            Summary = $"Duplicated from \"{source.Name}\".",
            SectionCount = copy.Sections.Count,
            CreatedUtc = utcNow
        });

        context.ResearchTemplates.Add(copy);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        InvalidateTemplateCaches(researcherId, workspaceId);
        return ToDto(copy, isWorkspaceArchived: false);
    }

    public async Task<ResearchTemplateDto> ActivateTemplateAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var gate = _workspaceLocks.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var target = await LoadGraphAsync(context, workspaceId, templateId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Template not found in this workspace.");

            if (target.Status == TemplateStatus.Archived)
            {
                throw new InvalidOperationException("Restore an archived template to Draft before activating it.");
            }

            if (target.Sections.Count == 0)
            {
                throw new InvalidOperationException("Add at least one section before activating this template.");
            }

            await DeactivateCurrentActiveAsync(context, workspaceId, utcNow, cancellationToken, exceptTemplateId: templateId).ConfigureAwait(false);

            target.Status = TemplateStatus.Active;
            target.ActivatedUtc = utcNow;
            target.UpdatedUtc = utcNow;
            target.ConcurrencyVersion++;

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            InvalidateTemplateCaches(researcherId, workspaceId);
            logger.LogInformation("Activated template {TemplateId} for workspace {WorkspaceId}", templateId, workspaceId);
            return ToDto(target, isWorkspaceArchived: false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ResearchTemplateDto> ArchiveTemplateAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var target = await LoadGraphAsync(context, workspaceId, templateId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Template not found in this workspace.");

        if (target.Status == TemplateStatus.Active)
        {
            throw new InvalidOperationException("Activate another template before archiving the currently active template.");
        }

        target.Status = TemplateStatus.Archived;
        target.UpdatedUtc = utcNow;
        target.ConcurrencyVersion++;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        InvalidateTemplateCaches(researcherId, workspaceId);
        return ToDto(target, isWorkspaceArchived: false);
    }

    public async Task<ResearchTemplateDto> RestoreArchivedToDraftAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var target = await LoadGraphAsync(context, workspaceId, templateId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Template not found in this workspace.");

        target.Status = TemplateStatus.Draft;
        target.UpdatedUtc = utcNow;
        target.ConcurrencyVersion++;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        InvalidateTemplateCaches(researcherId, workspaceId);
        return ToDto(target, isWorkspaceArchived: false);
    }

    public async Task DeleteInactiveTemplateAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var target = await context.ResearchTemplates
            .SingleOrDefaultAsync(t => t.Id == templateId && t.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Template not found in this workspace.");

        if (target.Status == TemplateStatus.Active)
        {
            throw new InvalidOperationException("Cannot delete the currently active template. Activate another template first.");
        }

        var storedFile = target.StoredFileName;
        var sectionIds = await context.ResearchTemplateSections.Where(s => s.ResearchTemplateId == templateId)
            .Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (await context.ResearchDocuments.AnyAsync(d => d.WorkspaceId == workspaceId && d.ActiveTemplateId == templateId, cancellationToken).ConfigureAwait(false) ||
            await context.ResearchDocumentSections.AnyAsync(s => s.TemplateSectionId.HasValue && sectionIds.Contains(s.TemplateSectionId.Value), cancellationToken).ConfigureAwait(false) ||
            await context.ResearchDocumentVersions.AnyAsync(v => v.WorkspaceId == workspaceId && v.DocumentStateSnapshotJson != null &&
                v.DocumentStateSnapshotJson.Contains(templateId.ToString()), cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("This template is retained by a manuscript or recovery checkpoint. Archive it to keep those dependencies recoverable.");
        if (!string.IsNullOrWhiteSpace(storedFile) && Path.GetFileName(storedFile) != storedFile)
            throw new InvalidOperationException("The retained template filename is invalid; no file or template was deleted.");
        var sharedOriginal = !string.IsNullOrWhiteSpace(storedFile) && await context.ResearchTemplates.AnyAsync(
            t => t.WorkspaceId == workspaceId && t.Id != templateId && t.StoredFileName == storedFile, cancellationToken).ConfigureAwait(false);
        context.ResearchTemplates.Remove(target);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(storedFile) && !sharedOriginal)
        {
            var wsRoot = workspaceStorageService.GetWorkspaceRootPath(researcherId, workspaceId);
            var fullPath = Path.Combine(wsRoot, "Templates", storedFile);
            if (File.Exists(fullPath))
            {
                DiskCachePathValidator.ValidatePathWithinRoot(wsRoot, fullPath);
                try { File.Delete(fullPath); } catch (IOException) { }
            }
        }

        InvalidateTemplateCaches(researcherId, workspaceId);
    }

    private static async Task DeactivateCurrentActiveAsync(
        ScholarDbContext context,
        Guid workspaceId,
        DateTime utcNow,
        CancellationToken cancellationToken,
        Guid? exceptTemplateId = null)
    {
        var active = await context.ResearchTemplates
            .Where(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active
                        && (!exceptTemplateId.HasValue || t.Id != exceptTemplateId.Value))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var item in active)
        {
            item.Status = TemplateStatus.Draft;
            item.UpdatedUtc = utcNow;
            item.ConcurrencyVersion++;
        }

        if (active.Count > 0)
        {
            // Flush deactivation before inserting/activating the new Active row so SQLite's unique filtered index stays satisfied.
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static void SyncSections(
        ScholarDbContext context,
        ResearchTemplate template,
        IReadOnlyList<TemplateSectionDto> incoming,
        DateTime utcNow)
    {
        var existingById = template.Sections.ToDictionary(s => s.Id);
        var keepIds = incoming.Select(s => s.Id).Where(id => id != Guid.Empty).ToHashSet();

        foreach (var toRemove in template.Sections.Where(s => !keepIds.Contains(s.Id)).ToList())
        {
            template.Sections.Remove(toRemove);
            context.ResearchTemplateSections.Remove(toRemove);
        }

        foreach (var dto in incoming)
        {
            if (string.IsNullOrWhiteSpace(dto.Title))
            {
                throw new ArgumentException("Every template section must have a title.");
            }

            ResearchTemplateSection entity;
            if (dto.Id != Guid.Empty && existingById.TryGetValue(dto.Id, out var existing))
            {
                entity = existing;
                entity.ParentSectionId = dto.ParentSectionId;
                entity.Title = Clean(dto.Title, ResearchTemplateSection.MaxTitleLength)!;
                entity.Classification = dto.Classification;
                entity.DisplayOrder = dto.DisplayOrder;
                entity.IsOptional = dto.IsOptional;
                entity.IsNumbered = dto.IsNumbered;
                entity.CustomNumberingPrefix = Clean(dto.CustomNumberingPrefix, 32);
                entity.UpdatedUtc = utcNow;
                ApplyGuidance(entity.Guidance, dto.Guidance);
            }
            else
            {
                entity = new ResearchTemplateSection
                {
                    Id = dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
                    ResearchTemplateId = template.Id,
                    ParentSectionId = dto.ParentSectionId,
                    Title = Clean(dto.Title, ResearchTemplateSection.MaxTitleLength)!,
                    Classification = dto.Classification,
                    DisplayOrder = dto.DisplayOrder,
                    IsOptional = dto.IsOptional,
                    IsNumbered = dto.IsNumbered,
                    CustomNumberingPrefix = Clean(dto.CustomNumberingPrefix, 32),
                    Guidance = FromGuidanceDto(dto.Guidance),
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                template.Sections.Add(entity);
                context.ResearchTemplateSections.Add(entity);
            }

            SyncSectionCustomFields(context, entity, dto.CustomFields, utcNow);
        }
    }

    private static void SyncSectionCustomFields(
        ScholarDbContext context,
        ResearchTemplateSection section,
        IReadOnlyList<SectionCustomFieldDto> incoming,
        DateTime utcNow)
    {
        if (incoming.Count > SectionCustomField.MaxFieldsPerSection)
        {
            throw new ArgumentException($"Section \"{section.Title}\" exceeds the maximum of {SectionCustomField.MaxFieldsPerSection} custom fields.");
        }

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var existingById = section.CustomFields.ToDictionary(f => f.Id);
        var keepIds = incoming.Select(f => f.Id).Where(id => id != Guid.Empty).ToHashSet();

        foreach (var toRemove in section.CustomFields.Where(f => !keepIds.Contains(f.Id)).ToList())
        {
            section.CustomFields.Remove(toRemove);
            context.SectionCustomFields.Remove(toRemove);
        }

        for (var i = 0; i < incoming.Count; i++)
        {
            var dto = incoming[i];
            if (string.IsNullOrWhiteSpace(dto.Name))
            {
                throw new ArgumentException($"Every custom field in section \"{section.Title}\" must have a name.");
            }

            var normalized = ResearchCustomField.NormalizeFieldName(dto.Name);
            if (!seenNames.Add(normalized))
            {
                throw new ArgumentException($"Duplicate custom field \"{dto.Name.Trim()}\" in section \"{section.Title}\".");
            }

            var options = dto.Options.Where(o => !string.IsNullOrWhiteSpace(o.Label)).Select(o => o.Label.Trim()).ToList();
            var validation = CustomFieldValueValidator.ValidateAndNormalize(dto.FieldType, dto.SerializedValue, isRequired: false, options);
            if (!validation.IsValid)
            {
                throw new ArgumentException($"Field \"{dto.Name}\" in section \"{section.Title}\": {validation.ErrorMessage}");
            }

            SectionCustomField entity;
            if (dto.Id != Guid.Empty && existingById.TryGetValue(dto.Id, out var existing))
            {
                entity = existing;
                entity.Name = Clean(dto.Name, ResearchCustomField.MaxNameLength)!;
                entity.NormalizedName = normalized;
                entity.Description = Clean(dto.Description, ResearchCustomField.MaxDescriptionLength);
                entity.FieldType = dto.FieldType;
                entity.SerializedValue = validation.NormalizedValue;
                entity.DefaultValue = Clean(dto.DefaultValue, ResearchCustomField.MaxSerializedValueLength);
                entity.IsRequired = dto.IsRequired;
                entity.IncludeInAiContext = dto.IncludeInAiContext;
                entity.DisplayOrder = i;
                entity.Status = dto.Status;
                entity.MappedStarterFieldId = dto.MappedStarterFieldId;
                entity.MappedStarterPropertyName = Clean(dto.MappedStarterPropertyName, 80);
                entity.OverrideMappedValue = dto.OverrideMappedValue;
                entity.UpdatedUtc = utcNow;

                foreach (var oldOpt in entity.Options.ToList())
                {
                    entity.Options.Remove(oldOpt);
                    context.SectionCustomFieldOptions.Remove(oldOpt);
                }
            }
            else
            {
                entity = new SectionCustomField
                {
                    Id = dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
                    TemplateSectionId = section.Id,
                    Name = Clean(dto.Name, ResearchCustomField.MaxNameLength)!,
                    NormalizedName = normalized,
                    Description = Clean(dto.Description, ResearchCustomField.MaxDescriptionLength),
                    FieldType = dto.FieldType,
                    SerializedValue = validation.NormalizedValue,
                    DefaultValue = Clean(dto.DefaultValue, ResearchCustomField.MaxSerializedValueLength),
                    IsRequired = dto.IsRequired,
                    IncludeInAiContext = dto.IncludeInAiContext,
                    DisplayOrder = i,
                    Status = dto.Status,
                    MappedStarterFieldId = dto.MappedStarterFieldId,
                    MappedStarterPropertyName = Clean(dto.MappedStarterPropertyName, 80),
                    OverrideMappedValue = dto.OverrideMappedValue,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                section.CustomFields.Add(entity);
                context.SectionCustomFields.Add(entity);
            }

            for (var j = 0; j < options.Count; j++)
            {
                var opt = new SectionCustomFieldOption
                {
                    Id = Guid.NewGuid(),
                    SectionCustomFieldId = entity.Id,
                    Label = Clean(options[j], ResearchCustomFieldOption.MaxLabelLength)!,
                    DisplayOrder = j
                };
                entity.Options.Add(opt);
                context.SectionCustomFieldOptions.Add(opt);
            }
        }
    }

    private async Task<Guid> EnsureAuthorizedAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        return currentUser.ResearcherId.Value;
    }

    private async Task<Guid> EnsureAuthorizedEditableAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        var researcherId = await EnsureAuthorizedAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var status = await context.Workspaces.AsNoTracking()
            .Where(w => w.Id == workspaceId && w.OwnerResearcherId == researcherId)
            .Select(w => w.Status)
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);

        if (status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before editing templates.");
        }

        return researcherId;
    }

    private void EnsureStillSameResearcher(Guid expectedResearcherId)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != expectedResearcherId)
        {
            throw new UnauthorizedAccessException("Researcher session changed or locked before the operation completed.");
        }
    }

    private void InvalidateTemplateCaches(Guid researcherId, Guid workspaceId)
    {
        memoryCache.Remove($"templates:list:{workspaceId:N}", workspaceId: workspaceId, researcherId: researcherId);
        memoryCache.InvalidateWorkspace(workspaceId);
    }

    private static async Task<ResearchTemplate?> LoadGraphAsync(
        ScholarDbContext context,
        Guid workspaceId,
        Guid templateId,
        bool asNoTracking,
        CancellationToken cancellationToken)
    {
        IQueryable<ResearchTemplate> query = context.ResearchTemplates
            .Include(t => t.Sections)
                .ThenInclude(s => s.CustomFields)
                    .ThenInclude(f => f.Options)
            .Include(t => t.Revisions)
            .AsSplitQuery();

        if (asNoTracking)
        {
            query = query.AsNoTracking();
        }

        return await query.SingleOrDefaultAsync(t => t.Id == templateId && t.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
    }

    private static ResearchTemplateDto ToDto(ResearchTemplate entity, bool isWorkspaceArchived)
    {
        var sectionList = entity.Sections.ToList();
        var numbering = TemplateHierarchyEngine.ComputeDisplayNumbering(sectionList, entity.Formatting);

        // Flatten in depth-first display order for tree/list rendering.
        var orderedSections = new List<TemplateSectionDto>(sectionList.Count);
        var byParent = sectionList
            .GroupBy(s => s.ParentSectionId ?? Guid.Empty)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.DisplayOrder).ToList());

        void Flatten(Guid parentKey)
        {
            if (!byParent.TryGetValue(parentKey, out var children)) return;
            foreach (var sec in children)
            {
                var disp = numbering.TryGetValue(sec.Id, out var n) ? n : new NumberedSectionDisplay(sec.Id, "", sec.Title, sec.NestingLevel);
                orderedSections.Add(new TemplateSectionDto(
                    sec.Id,
                    sec.ParentSectionId,
                    sec.Title,
                    disp.DisplayNumber,
                    disp.DisplayTitle,
                    sec.Classification,
                    sec.DisplayOrder,
                    disp.Depth,
                    sec.IsOptional,
                    sec.IsNumbered,
                    sec.CustomNumberingPrefix,
                    ToGuidanceDto(sec.Guidance),
                    sec.CustomFields.OrderBy(f => f.DisplayOrder).Select(f => new SectionCustomFieldDto(
                        f.Id, f.Name, f.Description, f.FieldType, f.SerializedValue, f.DefaultValue,
                        f.IsRequired, f.IncludeInAiContext, f.DisplayOrder, f.Status,
                        f.MappedStarterFieldId, f.MappedStarterPropertyName, f.OverrideMappedValue,
                        f.Options.OrderBy(o => o.DisplayOrder).Select(o => new SectionCustomFieldOptionDto(o.Id, o.Label, o.DisplayOrder)).ToList()
                    )).ToList()));

                Flatten(sec.Id);
            }
        }

        Flatten(Guid.Empty);

        var revisions = entity.Revisions
            .OrderByDescending(r => r.RevisionNumber)
            .Select(r => new TemplateRevisionDto(r.Id, r.RevisionNumber, r.Summary, r.SectionCount, r.CreatedUtc))
            .ToList();

        return new ResearchTemplateDto(
            entity.Id, entity.WorkspaceId, entity.Name, entity.Description,
            entity.Origin, entity.Status, entity.OriginalFileName, entity.StoredFileName,
            entity.FileContentHash, entity.ImportWarningsSummary,
            entity.Revision, entity.ConcurrencyVersion, isWorkspaceArchived,
            entity.CreatedUtc, entity.UpdatedUtc, entity.ActivatedUtc,
            ToFormattingDto(entity.Formatting), orderedSections, revisions);
    }

    private static TemplateFormattingDto ToFormattingDto(TemplateFormattingOptions f) => new(
        f.FontFamily, f.BodyFontSizePt, f.Heading1FontSizePt, f.Heading2FontSizePt, f.Heading3FontSizePt,
        f.LineSpacing, f.ParagraphSpacingAfterPt, f.TextAlignment, f.PageSize, f.PageOrientation,
        f.MarginTopCm, f.MarginBottomCm, f.MarginLeftCm, f.MarginRightCm,
        f.EnableChapterNumbering, f.EnableSectionNumbering, f.CitationStyle,
        f.NumberFiguresByChapter, f.NumberTablesByChapter)
        { Requirements = ReadFormattingRequirements(f.RequirementsJson) };

    private static IReadOnlyList<FormattingRequirementDto> ReadFormattingRequirements(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return System.Text.Json.JsonSerializer.Deserialize<List<FormattingRequirementDto>>(json) ?? []; }
        catch (System.Text.Json.JsonException) { return []; }
    }

    private static TemplateFormattingOptions FromFormattingDto(TemplateFormattingDto d)
    {
        var f = new TemplateFormattingOptions();
        ApplyFormatting(f, d);
        return f;
    }

    private static void ApplyFormatting(TemplateFormattingOptions target, TemplateFormattingDto src)
    {
        target.FontFamily = string.IsNullOrWhiteSpace(src.FontFamily) ? "Times New Roman" : src.FontFamily.Trim();
        target.BodyFontSizePt = Math.Clamp(src.BodyFontSizePt, 8, 24);
        target.Heading1FontSizePt = Math.Clamp(src.Heading1FontSizePt, 10, 32);
        target.Heading2FontSizePt = Math.Clamp(src.Heading2FontSizePt, 10, 28);
        target.Heading3FontSizePt = Math.Clamp(src.Heading3FontSizePt, 9, 24);
        target.LineSpacing = Math.Clamp(src.LineSpacing, 1.0, 3.0);
        target.ParagraphSpacingAfterPt = Math.Clamp(src.ParagraphSpacingAfterPt, 0, 36);
        target.TextAlignment = src.TextAlignment;
        target.PageSize = src.PageSize;
        target.PageOrientation = src.PageOrientation;
        target.MarginTopCm = Math.Clamp(src.MarginTopCm, 0.5, 6.0);
        target.MarginBottomCm = Math.Clamp(src.MarginBottomCm, 0.5, 6.0);
        target.MarginLeftCm = Math.Clamp(src.MarginLeftCm, 0.5, 6.0);
        target.MarginRightCm = Math.Clamp(src.MarginRightCm, 0.5, 6.0);
        target.EnableChapterNumbering = src.EnableChapterNumbering;
        target.EnableSectionNumbering = src.EnableSectionNumbering;
        target.CitationStyle = src.CitationStyle;
        target.NumberFiguresByChapter = src.NumberFiguresByChapter;
        target.NumberTablesByChapter = src.NumberTablesByChapter;
        if (src.Requirements.Count > 200 || src.Requirements.Any(r => r.Field.Length > 100 || r.Value.Length > 200 ||
            r.SourceLocation.Length > 200 || r.SourceText.Length > 1000 || !Enum.IsDefined(r.Origin)))
            throw new InvalidOperationException("Formatting requirement provenance exceeds its supported bounds.");
        target.RequirementsJson = src.Requirements.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(src.Requirements);
    }

    private static SectionGuidanceDto ToGuidanceDto(TemplateSectionGuidance g) => new(
        g.Purpose, g.Description, g.RequiredTopics, g.IncludeInformation, g.AvoidInformation,
        g.TargetWordCount, g.MinWordCount, g.MaxWordCount, g.WritingStyleOverride, g.ExplanationDepthOverride,
        g.RequireCitations, g.RequireAcademicSources, g.RequireProjectEvidence, g.IncludeResearchStarterContext,
        g.DiagramOrTableExpectations, g.AdditionalInstructions, g.GetLinkedObjectiveIds(), g.GetLinkedQuestionIds());

    private static TemplateSectionGuidance FromGuidanceDto(SectionGuidanceDto d)
    {
        var g = new TemplateSectionGuidance();
        ApplyGuidance(g, d);
        return g;
    }

    private static void ApplyGuidance(TemplateSectionGuidance target, SectionGuidanceDto src)
    {
        target.Purpose = Clean(src.Purpose, 1000);
        target.Description = Clean(src.Description, 2000);
        target.RequiredTopics = Clean(src.RequiredTopics, 2000);
        target.IncludeInformation = Clean(src.IncludeInformation, 2000);
        target.AvoidInformation = Clean(src.AvoidInformation, 2000);
        target.TargetWordCount = src.TargetWordCount is > 0 ? src.TargetWordCount : null;
        target.MinWordCount = src.MinWordCount is > 0 ? src.MinWordCount : null;
        target.MaxWordCount = src.MaxWordCount is > 0 ? src.MaxWordCount : null;
        target.WritingStyleOverride = src.WritingStyleOverride;
        target.ExplanationDepthOverride = src.ExplanationDepthOverride;
        target.RequireCitations = src.RequireCitations;
        target.RequireAcademicSources = src.RequireAcademicSources;
        target.RequireProjectEvidence = src.RequireProjectEvidence;
        target.IncludeResearchStarterContext = src.IncludeResearchStarterContext;
        target.DiagramOrTableExpectations = Clean(src.DiagramOrTableExpectations, 1000);
        target.AdditionalInstructions = Clean(src.AdditionalInstructions, 2000);
        target.SetLinkedObjectiveIds(src.LinkedObjectiveIds);
        target.SetLinkedQuestionIds(src.LinkedQuestionIds);
    }

    private static string? Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}
