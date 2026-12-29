using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Diagrams;

/// <summary>
/// Workspace-scoped Diagram Studio service managing persistent editable DiagramArtifacts,
/// atomic SVG/PNG rendering into protected workspace storage, revisions, safe restoration,
/// and AI-assisted diagram generation/refinement.
/// </summary>
public sealed class DiagramStudioService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IFeatureAccessPolicy featureAccess,
    IWorkspaceStorageService workspaceStorage,
    IDiagramRenderingEngine renderer,
    IResearchContextService researchContextService,
    IAiGenerationService aiGenerationService,
    IAiProviderProfileService providerProfileService,
    TimeProvider timeProvider,
    ILogger<DiagramStudioService> logger) : IDiagramStudioService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public async Task<IReadOnlyList<DiagramArtifactDto>> ListForWorkspaceAsync(
        Guid workspaceId, string? search = null, DiagramCategory? category = null, CancellationToken ct = default)
    {
        var ws = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var items = await db.DiagramArtifacts.AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId)
            .OrderByDescending(d => d.UpdatedUtc)
            .ToListAsync(ct).ConfigureAwait(false);

        var usageCounts = await db.DocumentFigureAnchors.AsNoTracking()
            .Where(f => f.WorkspaceId == workspaceId && f.DiagramArtifactId.HasValue)
            .GroupBy(f => f.DiagramArtifactId!.Value)
            .Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct).ConfigureAwait(false);

        var wsRoot = workspaceStorage.GetWorkspaceRootPath(ws.OwnerResearcherId, ws.Id);
        var dtos = items.Select(d => MapDto(d, wsRoot, usageCounts.GetValueOrDefault(d.Id, 0))).ToList();

        if (category.HasValue) dtos = dtos.Where(d => d.Category == category.Value).ToList();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            dtos = dtos.Where(d =>
                d.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.Caption.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (d.Description?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        }
        return dtos;
    }

    public async Task<DiagramArtifactDto?> GetByIdAsync(Guid workspaceId, Guid diagramId, CancellationToken ct = default)
    {
        var ws = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var entity = await db.DiagramArtifacts.AsNoTracking()
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId && d.Id == diagramId, ct).ConfigureAwait(false);
        if (entity is null) return null;

        var count = await db.DocumentFigureAnchors.AsNoTracking()
            .CountAsync(f => f.WorkspaceId == workspaceId && f.DiagramArtifactId == diagramId, ct).ConfigureAwait(false);
        return MapDto(entity, workspaceStorage.GetWorkspaceRootPath(ws.OwnerResearcherId, ws.Id), count);
    }

    public async Task<DiagramArtifactDto> SaveDiagramAsync(SaveDiagramArtifactRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title)) throw new InvalidOperationException("Diagram title is required.");

        var ws = await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);
        var rendered = renderer.Render(request.Definition, includePng: true);
        if (!rendered.Succeeded)
        {
            throw new InvalidOperationException(rendered.ErrorMessage ?? "Diagram definition failed validation.");
        }

        var sourceSyntax = string.IsNullOrWhiteSpace(request.SourceSyntax)
            ? renderer.GenerateSourceSyntax(request.Definition)
            : request.SourceSyntax.Trim();
        var defJson = JsonSerializer.Serialize(request.Definition, JsonOpts);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        DiagramArtifact entity;
        if (request.DiagramId.HasValue)
        {
            entity = await db.DiagramArtifacts
                .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId && d.Id == request.DiagramId.Value, ct)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Diagram artifact was not found.");

            if (request.ExpectedConcurrencyVersion.HasValue && entity.ConcurrencyVersion != request.ExpectedConcurrencyVersion.Value)
            {
                throw new InvalidOperationException("Diagram was modified concurrently. Reload before saving.");
            }
            entity.CurrentRevisionNumber++;
            entity.ConcurrencyVersion++;
        }
        else
        {
            entity = new DiagramArtifact
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                Origin = request.Origin,
                CurrentRevisionNumber = 1,
                ConcurrencyVersion = 1,
                CreatedUtc = utcNow
            };
            db.DiagramArtifacts.Add(entity);
        }

        // Atomic write of rendered SVG & PNG into protected workspace storage
        var wsRoot = workspaceStorage.GetWorkspaceRootPath(ws.OwnerResearcherId, ws.Id);
        var diagramsDir = Path.Combine(wsRoot, "Diagrams");
        Directory.CreateDirectory(diagramsDir);

        var svgRel = Path.Combine("Diagrams", $"diag_{entity.Id:N}_r{entity.CurrentRevisionNumber}.svg");
        var pngRel = Path.Combine("Diagrams", $"diag_{entity.Id:N}_r{entity.CurrentRevisionNumber}.png");
        await WriteFileAtomicallyAsync(Path.Combine(wsRoot, svgRel), System.Text.Encoding.UTF8.GetBytes(rendered.SanitizedSvg), ct).ConfigureAwait(false);
        if (rendered.PngBytes is { Length: > 0 })
        {
            await WriteFileAtomicallyAsync(Path.Combine(wsRoot, pngRel), rendered.PngBytes, ct).ConfigureAwait(false);
        }

        entity.Title = request.Title.Trim();
        entity.DiagramType = request.DiagramType;
        entity.LayoutDirection = request.LayoutDirection;
        entity.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        entity.Caption = string.IsNullOrWhiteSpace(request.Caption) ? entity.Title : request.Caption.Trim();
        entity.SourceAttribution = string.IsNullOrWhiteSpace(request.SourceAttribution) ? null : request.SourceAttribution.Trim();
        entity.LinkedReferenceId = request.LinkedReferenceId;
        entity.LinkedObjectiveId = request.LinkedObjectiveId;
        entity.LinkedRequirementLabel = string.IsNullOrWhiteSpace(request.LinkedRequirementLabel) ? null : request.LinkedRequirementLabel.Trim();
        entity.DefinitionJson = defJson;
        entity.SourceSyntax = sourceSyntax;
        entity.RenderedSvgRelativePath = svgRel;
        entity.RenderedPngRelativePath = rendered.PngBytes is { Length: > 0 } ? pngRel : null;
        entity.RendererVersion = renderer.RendererVersion;
        entity.UpdatedUtc = utcNow;

        db.DiagramRevisions.Add(new DiagramRevision
        {
            Id = Guid.NewGuid(),
            DiagramArtifactId = entity.Id,
            WorkspaceId = request.WorkspaceId,
            RevisionNumber = entity.CurrentRevisionNumber,
            Label = string.IsNullOrWhiteSpace(request.RevisionLabel) ? $"Revision {entity.CurrentRevisionNumber}" : request.RevisionLabel.Trim(),
            ChangeDescription = $"Saved {entity.DiagramType} ({request.Definition.Nodes.Count} nodes / {request.Definition.ChartPoints?.Count ?? 0} data points)",
            IsProtected = request.ProtectRevision,
            DefinitionJson = defJson,
            SourceSyntax = sourceSyntax,
            CreatedUtc = utcNow
        });

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var count = await db.DocumentFigureAnchors.AsNoTracking()
            .CountAsync(f => f.WorkspaceId == request.WorkspaceId && f.DiagramArtifactId == entity.Id, ct).ConfigureAwait(false);
        return MapDto(entity, wsRoot, count);
    }

    public async Task<DiagramArtifactDto> DuplicateDiagramAsync(Guid workspaceId, Guid diagramId, string? newTitle = null, CancellationToken ct = default)
    {
        var existing = await GetByIdAsync(workspaceId, diagramId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Diagram artifact was not found.");

        return await SaveDiagramAsync(new SaveDiagramArtifactRequest(
            workspaceId, null,
            string.IsNullOrWhiteSpace(newTitle) ? $"{existing.Title} (Copy)" : newTitle.Trim(),
            existing.DiagramType, DiagramOrigin.Manual, existing.LayoutDirection,
            existing.Caption, existing.Definition, existing.SourceSyntax, existing.Description,
            existing.SourceAttribution, existing.LinkedReferenceId, existing.LinkedObjectiveId, existing.LinkedRequirementLabel,
            "Duplicated from existing diagram"), ct).ConfigureAwait(false);
    }

    public async Task DeleteDiagramAsync(Guid workspaceId, Guid diagramId, bool forceDeleteUsedInDocument = false, CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var entity = await db.DiagramArtifacts.FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId && d.Id == diagramId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Diagram artifact was not found.");

        var usedAnchors = await db.DocumentFigureAnchors
            .Where(f => f.WorkspaceId == workspaceId && f.DiagramArtifactId == diagramId)
            .ToListAsync(ct).ConfigureAwait(false);

        if (usedAnchors.Count > 0 && !forceDeleteUsedInDocument)
        {
            throw new InvalidOperationException(
                $"Cannot delete \"{entity.Title}\" because it is inserted in {usedAnchors.Count} figure(s) inside your manuscript. Remove the figure(s) or confirm force deletion.");
        }

        foreach (var a in usedAnchors) a.DiagramArtifactId = null;
        db.DiagramArtifacts.Remove(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DiagramRevisionDto>> ListRevisionsAsync(Guid workspaceId, Guid diagramId, CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        return await db.DiagramRevisions.AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId && r.DiagramArtifactId == diagramId)
            .OrderByDescending(r => r.RevisionNumber)
            .Select(r => new DiagramRevisionDto(r.Id, r.DiagramArtifactId, r.RevisionNumber, r.Label, r.ChangeDescription, r.IsProtected, r.CreatedUtc))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<DiagramArtifactDto> RestoreRevisionAsync(Guid workspaceId, Guid diagramId, Guid revisionId, CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var rev = await db.DiagramRevisions.AsNoTracking()
            .FirstOrDefaultAsync(r => r.WorkspaceId == workspaceId && r.DiagramArtifactId == diagramId && r.Id == revisionId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Diagram revision was not found.");

        var current = await GetByIdAsync(workspaceId, diagramId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Diagram artifact was not found.");

        var def = JsonSerializer.Deserialize<DiagramDefinitionModel>(rev.DefinitionJson, JsonOpts) ?? current.Definition;
        return await SaveDiagramAsync(new SaveDiagramArtifactRequest(
            workspaceId, diagramId, current.Title, def.DiagramType, current.Origin, def.LayoutDirection,
            current.Caption, def, rev.SourceSyntax, current.Description, current.SourceAttribution,
            current.LinkedReferenceId, current.LinkedObjectiveId, current.LinkedRequirementLabel,
            $"Restored from Rev {rev.RevisionNumber}"), ct).ConfigureAwait(false);
    }

    public async Task<AiDiagramPreviewDto> GenerateAiDiagramPreviewAsync(AiDiagramGenerationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var access = featureAccess.Evaluate(AppFeature.AiResearchAssistant);
        if (!access.IsAllowed)
        {
            throw new UnauthorizedAccessException(access.DenialReason ?? FeatureAccessPolicy.GuestAiRestrictionMessage);
        }

        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);

        var profiles = await providerProfileService.ListForCurrentResearcherAsync(ct).ConfigureAwait(false);
        var chosen = request.PreferredProviderProfileId.HasValue
            ? profiles.FirstOrDefault(p => p.Id == request.PreferredProviderProfileId.Value && p.IsEnabled)
            : profiles.FirstOrDefault(p => p.IsEnabled && p.IsDefaultGeneration) ?? profiles.FirstOrDefault(p => p.IsEnabled);

        if (chosen?.AdapterKind == AiAdapterKind.SkiliteCloudManaged)
        {
            var managedAccess = featureAccess.Evaluate(AppFeature.ManagedCloudAi);
            if (!managedAccess.IsAllowed)
            {
                return FailedPreview(request, managedAccess.DenialReason ?? "Managed Skilite Cloud AI requires a Companion or Platinum subscription.", utcNow);
            }
        }

        if (chosen?.AdapterKind != AiAdapterKind.OllamaLocal && !request.UserAuthorizedExternalTransmission)
        {
            return FailedPreview(request, "Explicit consent is required before sending project context to an external AI provider.", utcNow);
        }

        var ctxSnap = await researchContextService.BuildSnapshotAsync(new BuildResearchContextRequest(
            request.WorkspaceId,
            $"Generate a {request.DiagramType} diagram for this software engineering research project. {request.Instructions}",
            ResearchContextMode.ProjectDocumentation,
            ResearchRequestType.TechnicalExplanation,
            IncludeAcademicRetrieval: false,
            IncludeProjectEvidence: true), ct).ConfigureAwait(false);

        var sys = "You are Skilite Scholar's Software Engineering Diagram Architect. " +
                  "Return ONLY a JSON object with keys: title, caption, explanation, nodes ([{id,label,shape,subtitleOrStereotype,attributes,methods}]), edges ([{id,fromNodeId,toNodeId,label,relationKind}]), chartPoints ([{label,value}]). " +
                  "Use authentic notation for the requested diagram type. Never invent fabricated statistical benchmarks.";

        var user = $"Action: {request.Action}\nDiagram Type: {request.DiagramType}\nLayout: {request.LayoutDirection}\n" +
                   $"Instructions: {request.Instructions ?? "Generate a clear, accurate academic software engineering diagram."}\n\n" +
                   $"Project Context:\n{researchContextService.FormatReadablePreview(ctxSnap)}";

        var aiResp = await aiGenerationService.GenerateTextAsync(
            new AiExecutionRouteOverride(null, request.ModelOverride, AiTaskRole.DiagramGeneration),
            sys, user, request.WorkspaceId, maxOutputTokens: 1400, temperature: 0.25f, expectJsonObject: true, cancellationToken: ct).ConfigureAwait(false);

        if (!aiResp.Succeeded)
        {
            return FailedPreview(request, aiResp.ErrorMessage ?? "AI diagram generation failed.", utcNow);
        }

        var (title, caption, explanation, def) = ParseAiDiagramJsonOrFallback(request, aiResp.Content);
        var validation = renderer.ValidateDefinition(def);
        var rendered = renderer.Render(def, includePng: false);
        var syntax = renderer.GenerateSourceSyntax(def);

        logger.LogInformation("Generated Phase 8 AI diagram preview ({Type}) for workspace {WorkspaceId}", request.DiagramType, request.WorkspaceId);

        return new AiDiagramPreviewDto(
            Guid.NewGuid(),
            rendered.Succeeded,
            request.DiagramType,
            title,
            caption,
            request.IncludeAcademicExplanation ? explanation : null,
            def,
            syntax,
            rendered.SanitizedSvg,
            validation,
            aiResp.ReturnedModelId ?? request.ModelOverride,
            aiResp.InputTokens,
            aiResp.OutputTokens,
            rendered.Succeeded ? null : rendered.ErrorMessage,
            utcNow);
    }

    public async Task<(string SvgContent, byte[]? PngBytes, string DefinitionJson, string SourceSyntax)> ExportDiagramAssetsAsync(
        Guid workspaceId, Guid diagramId, CancellationToken ct = default)
    {
        var dto = await GetByIdAsync(workspaceId, diagramId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Diagram artifact was not found.");

        var rendered = renderer.Render(dto.Definition, includePng: true);
        if (!rendered.Succeeded) throw new InvalidOperationException(rendered.ErrorMessage ?? "Could not render diagram for export.");

        var exportOpts = new JsonSerializerOptions(JsonOpts) { WriteIndented = true };
        exportOpts.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        var defJson = JsonSerializer.Serialize(dto.Definition, exportOpts);
        return (rendered.SanitizedSvg, rendered.PngBytes, defJson, dto.SourceSyntax);
    }

    private (string Title, string Caption, string Explanation, DiagramDefinitionModel Def) ParseAiDiagramJsonOrFallback(
        AiDiagramGenerationRequest req, string rawContent)
    {
        try
        {
            var trimmed = rawContent.Trim();
            var start = trimmed.IndexOf('{');
            var end = trimmed.LastIndexOf('}');
            if (start >= 0 && end > start) trimmed = trimmed[start..(end + 1)];

            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            var title = root.TryGetProperty("title", out var t) && !string.IsNullOrWhiteSpace(t.GetString())
                ? t.GetString()!
                : $"{req.DiagramType} Diagram";
            var caption = root.TryGetProperty("caption", out var c) && !string.IsNullOrWhiteSpace(c.GetString())
                ? c.GetString()!
                : $"Proposed {req.DiagramType} for the research system.";
            var explanation = root.TryGetProperty("explanation", out var ex) && !string.IsNullOrWhiteSpace(ex.GetString())
                ? ex.GetString()!
                : $"As illustrated in the figure, the proposed {req.DiagramType} depicts the core components and interactions of the system.";

            var nodes = root.TryGetProperty("nodes", out var nEl) && nEl.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Deserialize<List<DiagramNodeModel>>(nEl.GetRawText(), JsonOpts) ?? []
                : [];
            var edges = root.TryGetProperty("edges", out var eEl) && eEl.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Deserialize<List<DiagramEdgeModel>>(eEl.GetRawText(), JsonOpts) ?? []
                : [];
            var pts = root.TryGetProperty("chartPoints", out var pEl) && pEl.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Deserialize<List<ChartDataPointModel>>(pEl.GetRawText(), JsonOpts)
                : null;

            var parsedDef = new DiagramDefinitionModel(1, req.DiagramType, req.LayoutDirection, nodes, edges, pts);
            if (renderer.ValidateDefinition(parsedDef).IsValid)
            {
                return (title, caption, explanation, parsedDef);
            }
        }
        catch { }

        // Fallback: try parsing Mermaid syntax if returned, else use clean starter template for the requested type
        var fromSyntax = renderer.TryParseSourceSyntax(req.DiagramType, rawContent);
        var fallbackDef = fromSyntax is not null && renderer.ValidateDefinition(fromSyntax).IsValid
            ? fromSyntax
            : renderer.CreateStarterTemplate(req.DiagramType);
        return ($"{req.DiagramType} Diagram", $"Proposed {req.DiagramType}", $"Structured {req.DiagramType} aligned with workspace context.", fallbackDef);
    }

    private static async Task WriteFileAtomicallyAsync(string destPath, byte[] bytes, CancellationToken ct)
    {
        var tmp = destPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
            File.Move(tmp, destPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }
        }
    }

    private static DiagramArtifactDto MapDto(DiagramArtifact d, string wsRoot, int linkedCount)
    {
        DiagramDefinitionModel def;
        try { def = JsonSerializer.Deserialize<DiagramDefinitionModel>(d.DefinitionJson, JsonOpts) ?? DiagramDefinitionModel.Empty(d.DiagramType); }
        catch { def = DiagramDefinitionModel.Empty(d.DiagramType); }

        var cat = (int)d.DiagramType switch
        {
            < 10 => DiagramCategory.Uml,
            < 20 => DiagramCategory.SoftwareDevelopment,
            < 30 => DiagramCategory.AcademicResearch,
            _ => DiagramCategory.ChartsAndData
        };

        return new DiagramArtifactDto(
            d.Id, d.WorkspaceId, d.Title, d.DiagramType, cat, d.Origin, d.LayoutDirection,
            d.Description, d.Caption, d.SourceAttribution, d.LinkedReferenceId, d.LinkedObjectiveId,
            d.LinkedRequirementLabel, def, d.SourceSyntax,
            string.IsNullOrWhiteSpace(d.RenderedSvgRelativePath) ? null : Path.Combine(wsRoot, d.RenderedSvgRelativePath),
            string.IsNullOrWhiteSpace(d.RenderedPngRelativePath) ? null : Path.Combine(wsRoot, d.RenderedPngRelativePath),
            d.RendererVersion, d.CurrentRevisionNumber, d.ConcurrencyVersion, linkedCount, d.CreatedUtc, d.UpdatedUtc);
    }

    private static AiDiagramPreviewDto FailedPreview(AiDiagramGenerationRequest req, string err, DateTime utcNow) =>
        new(Guid.NewGuid(), false, req.DiagramType, string.Empty, string.Empty, null,
            DiagramDefinitionModel.Empty(req.DiagramType), string.Empty, string.Empty,
            new DiagramValidationResult(false, [err], []), null, 0, 0, err, utcNow);

    private async Task<Workspace> AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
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
        return ws;
    }
}
