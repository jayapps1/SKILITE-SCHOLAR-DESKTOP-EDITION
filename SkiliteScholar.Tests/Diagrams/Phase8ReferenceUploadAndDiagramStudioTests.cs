using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Diagrams;

public sealed partial class Phase8ReferenceUploadAndDiagramStudioTests
{
    private sealed class DirectDbTemplateService(IDbContextFactory<ScholarDbContext> dbFactory) : IResearchTemplateService
    {
        public async Task<ResearchTemplateDto?> GetActiveForWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var tpl = await db.ResearchTemplates.AsNoTracking().Include(t => t.Sections)
                .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active, ct);
            if (tpl is null) return null;

            var sections = tpl.Sections.OrderBy(s => s.DisplayOrder)
                .Select(s => new TemplateSectionDto(
                    s.Id, s.ParentSectionId, s.Title, s.CustomNumberingPrefix ?? string.Empty,
                    string.IsNullOrWhiteSpace(s.CustomNumberingPrefix) ? s.Title : $"{s.CustomNumberingPrefix} {s.Title}",
                    s.Classification, s.DisplayOrder, s.NestingLevel, s.IsOptional, s.IsNumbered, s.CustomNumberingPrefix,
                    SectionGuidanceDto.Empty, []))
                .ToList();

            return new ResearchTemplateDto(
                tpl.Id, tpl.WorkspaceId, tpl.Name, tpl.Description, tpl.Origin, tpl.Status,
                tpl.OriginalFileName, tpl.StoredFileName, tpl.FileContentHash, tpl.ImportWarningsSummary,
                tpl.Revision, tpl.ConcurrencyVersion, false, tpl.CreatedUtc, tpl.UpdatedUtc, tpl.ActivatedUtc,
                TemplateFormattingDto.Default, sections, []);
        }
        public Task<IReadOnlyList<ResearchTemplateSummaryDto>> ListForWorkspaceAsync(Guid w, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto?> GetByIdAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> CreateFromBuiltInAsync(Guid w, bool a = false, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> CreateManualDraftAsync(Guid w, string n, string? d, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> SaveImportedTemplateAsync(Guid w, CommitDocxImportRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> SaveTemplateAsync(Guid w, Guid t, SaveResearchTemplateRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> DuplicateTemplateAsync(Guid w, Guid t, string? n = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> ActivateTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> ArchiveTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> RestoreArchivedToDraftAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteInactiveTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeAiGen : IAiGenerationService
    {
        public int CallCount { get; private set; }
        public string? ResponseOverride { get; set; }
        public string? CapturedUserPrompt { get; private set; }
        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken ct = default)
        {
            CallCount++;
            CapturedUserPrompt = userPrompt;
            const string json = """
                {
                  "title": "Proposed Micro-Layered Desktop Architecture",
                  "caption": "Proposed Clean Architecture for Skilite Scholar Desktop",
                  "explanation": "As illustrated in Figure 3.1, the desktop application separates presentation, application logic, domain rules, and SQLite persistence.",
                  "nodes": [
                    {"id":"ui","label":"WPF Presentation","shape":"component","subtitleOrStereotype":"<<UI>>"},
                    {"id":"app","label":"Application Services","shape":"component","subtitleOrStereotype":"<<Use Cases>>"},
                    {"id":"db","label":"SQLite Knowledge Base","shape":"cylinder","subtitleOrStereotype":"<<Storage>>"}
                  ],
                  "edges": [
                    {"id":"e1","fromNodeId":"ui","toNodeId":"app","label":"commands","relationKind":"arrow"},
                    {"id":"e2","fromNodeId":"app","toNodeId":"db","label":"persists","relationKind":"arrow"}
                  ]
                }
                """;
            return Task.FromResult(new AiGenerationResponse(
                true, Guid.NewGuid(), ResponseOverride ?? json, "req_diag", modelOverride ?? "gpt-4o-mini",
                310, 140, AiUsageMeasurementKind.Estimated, 0.0007m, null, 40, AiErrorCategory.None, null, DateTime.UtcNow));
        }
    }

    private sealed class FakeContextSvc : IResearchContextService
    {
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken ct = default)
        {
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Phase 8 Project", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, [], [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o-mini", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_8", assembled, []));
        }
        public string FormatReadablePreview(ResearchContextSnapshot snapshot) => "Software Architecture Context";
    }

    private sealed class FakeProviders : IAiProviderProfileService
    {
        public Task<IReadOnlyList<AiProviderProfileDto>> ListForCurrentResearcherAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AiProviderProfileDto>>([]);
        public Task<AiProviderProfileDto?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<AiProviderProfileDto?>(null);
        public Task<AiProviderProfileDto> SaveProfileAsync(SaveAiProviderProfileRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProfileAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetEnabledAsync(Guid id, bool e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetDefaultAsync(Guid id, bool g, bool e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AiModelDefinitionDto> RegisterManualModelAsync(RegisterManualModelRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveModelAsync(Guid pid, Guid mid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProfileConnectionTestResult> TestConnectionAsync(Guid pid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task EnsureLegacyOpenAiMigratedAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> TryReadProfileCredentialAsync(Guid rid, Guid pid, AiAdapterKind k, CancellationToken ct = default) => Task.FromResult<string?>("sk-test");
    }

    private sealed class Harness
    {
        public required IDbContextFactory<ScholarDbContext> DbFactory { get; init; }
        public required CurrentUserContext UserContext { get; init; }
        public required NativeDiagramRenderingEngine Renderer { get; init; }
        public required DiagramStudioService DiagramSvc { get; init; }
        public required DocumentFigureService FigureSvc { get; init; }
        public required ResearchDocumentService DocSvc { get; init; }
        public required UnifiedReferenceLibraryService RefLib { get; init; }
        public required ManuscriptReviewService ReviewSvc { get; init; }
        public required FakeAiGen FakeAi { get; init; }
        public required WorkspaceStorageService Storage { get; init; }
    }

    private static Harness CreateHarness(IsolatedStorageScope scope)
    {
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        using (var db = scope.ContextFactory.CreateDbContext()) db.Database.Migrate();

        var userCtx = new CurrentUserContext();
        var policy = new FeatureAccessPolicy(userCtx);
        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var tplSvc = new DirectDbTemplateService(scope.ContextFactory);
        var docSvc = new ResearchDocumentService(scope.ContextFactory, userCtx, policy, tplSvc, storage, TimeProvider.System, NullLogger<ResearchDocumentService>.Instance);
        var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, userCtx, new ReferenceMetadataParser(), TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance);
        var citeSvc = new DocumentCitationService(scope.ContextFactory, userCtx, refLib, new CitationFormattingEngine(), TimeProvider.System);
        var renderer = new NativeDiagramRenderingEngine();
        var fakeAi = new FakeAiGen();
        var diagSvc = new DiagramStudioService(scope.ContextFactory, userCtx, policy, storage, renderer, new FakeContextSvc(), fakeAi, new FakeProviders(), TimeProvider.System, NullLogger<DiagramStudioService>.Instance);
        var figSvc = new DocumentFigureService(scope.ContextFactory, userCtx, storage, TimeProvider.System);
        var reviewSvc = new ManuscriptReviewService(scope.ContextFactory, userCtx, policy, citeSvc, new FakeContextSvc(), fakeAi, new FakeProviders(), TimeProvider.System, NullLogger<ManuscriptReviewService>.Instance);

        return new Harness
        {
            DbFactory = scope.ContextFactory,
            UserContext = userCtx,
            Renderer = renderer,
            DiagramSvc = diagSvc,
            FigureSvc = figSvc,
            DocSvc = docSvc,
            RefLib = refLib,
            ReviewSvc = reviewSvc,
            FakeAi = fakeAi,
            Storage = storage
        };
    }

    private static async Task<(Guid UserId, Guid WorkspaceId, ResearchDocumentDto Doc)> SeedChapter3WorkspaceAsync(Harness h, bool isGuest = false)
    {
        var now = DateTime.UtcNow;
        Guid userId;
        if (isGuest)
        {
            var transfer = new GuestWorkspaceTransferService(h.DbFactory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);
            await transfer.EnsureGuestOwnerAccountAsync();
            userId = GuestIdentity.GuestOwnerId;
        }
        else
        {
            userId = Guid.NewGuid();
            await using var db = h.DbFactory.CreateDbContext();
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = userId,
                NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                CreatedUtc = now,
                UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }

        var wsId = Guid.NewGuid();
        var tplId = Guid.NewGuid();
        await using (var db = h.DbFactory.CreateDbContext())
        {
            db.Workspaces.Add(new Workspace
            {
                Id = wsId,
                OwnerResearcherId = userId,
                Title = "Intelligent Academic Software Platform",
                ShortDescription = "Phase 8 verification",
                ResearchMode = ResearchMode.Hybrid,
                Status = WorkspaceStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now,
                LastOpenedUtc = now
            });
            db.ResearchTemplates.Add(new ResearchTemplate
            {
                Id = tplId,
                WorkspaceId = wsId,
                Name = "Engineering Thesis Template",
                Origin = TemplateOrigin.Manual,
                Status = TemplateStatus.Active,
                Revision = 1,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchTemplateSections.AddRange(
                new ResearchTemplateSection { Id = Guid.NewGuid(), ResearchTemplateId = tplId, CustomNumberingPrefix = "3.1", Title = "System Architecture", Classification = SectionClassification.SystemArchitecture, DisplayOrder = 0, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                new ResearchTemplateSection { Id = Guid.NewGuid(), ResearchTemplateId = tplId, CustomNumberingPrefix = "3.2", Title = "Database Design", Classification = SectionClassification.DatabaseDesign, DisplayOrder = 1, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now }
            );
            await db.SaveChangesAsync();
        }

        await h.Storage.EnsureWorkspaceDirectoriesAsync(userId, wsId);
        if (isGuest) h.UserContext.EnterGuestMode();
        else h.UserContext.SetAuthenticated(userId, "+233201112222", "Dr. Ama Mensah", "AM", null, Guid.NewGuid());

        var doc = await h.DocSvc.GetOrInitializeForWorkspaceAsync(wsId);
        return (userId, wsId, doc);
    }

    [Fact]
    public void DiagramRenderingEngine_SupportsAll23Types_ValidatesDefinitions_SanitizesSvg_AndExportsValidPng()
    {
        var engine = new NativeDiagramRenderingEngine();
        var allTypes = engine.GetSupportedTypes();
        Assert.Equal(23, allTypes.Count);

        // Render every single one of the 23 supported diagram types and verify SVG + PNG magic bytes
        foreach (var desc in allTypes)
        {
            var starter = engine.CreateStarterTemplate(desc.Type);
            var rendered = engine.Render(starter, includePng: true);
            Assert.True(rendered.Succeeded, $"Failed to render {desc.Type}: {rendered.ErrorMessage}");
            Assert.Contains("<svg", rendered.SanitizedSvg);
            Assert.NotNull(rendered.PngBytes);
            Assert.True(rendered.PngBytes.Length > 32);
            // Verify valid PNG magic header
            Assert.Equal(0x89, rendered.PngBytes[0]);
            Assert.Equal(0x50, rendered.PngBytes[1]);
            Assert.Equal(0x4E, rendered.PngBytes[2]);
            Assert.Equal(0x47, rendered.PngBytes[3]);
        }

        // SVG sanitization MUST strip <script>, onload=, and javascript: URIs
        var malicious = "<svg onload=\"alert(1)\"><script>steal()</script><a href=\"javascript:evil()\"><rect width=\"10\" height=\"10\"/></a></svg>";
        var sanitized = engine.SanitizeSvg(malicious);
        Assert.DoesNotContain("<script", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onload", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", sanitized, StringComparison.OrdinalIgnoreCase);

        // Validation rejects invalid definitions (empty nodes, unknown edge node, chart without data, negative pie)
        Assert.False(engine.ValidateDefinition(DiagramDefinitionModel.Empty(DiagramType.SystemArchitecture)).IsValid);
        Assert.False(engine.ValidateDefinition(DiagramDefinitionModel.Empty(DiagramType.BarChart)).IsValid);
        Assert.False(engine.ValidateDefinition(new DiagramDefinitionModel(1, DiagramType.PieChart, DiagramLayoutDirection.LeftToRight, [], [], [new("A", -5)])).IsValid);
    }

    [Fact]
    public async Task DiagramStudioAndReportIntegration_InsertDirectly_DynamicSyncOnEdit_FigureNumbering_AndReviewChecks()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc) = await SeedChapter3WorkspaceAsync(h);
        var archSec = doc.Sections[0]; // 3.1 System Architecture
        var dbSec = doc.Sections[1];   // 3.2 Database Design

        // 1. Create System Architecture & ERD diagrams
        var archDiag = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            wsId, null, "Skilite System Architecture", DiagramType.SystemArchitecture, DiagramOrigin.Manual,
            DiagramLayoutDirection.TopToBottom, "Layered Architecture of Skilite Scholar",
            h.Renderer.CreateStarterTemplate(DiagramType.SystemArchitecture)));

        var erdDiag = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            wsId, null, "Core Research ERD", DiagramType.EntityRelationshipDiagram, DiagramOrigin.Manual,
            DiagramLayoutDirection.LeftToRight, "Relational Database Schema",
            h.Renderer.CreateStarterTemplate(DiagramType.EntityRelationshipDiagram)));

        Assert.True(File.Exists(archDiag.RenderedSvgFullPath));
        Assert.True(File.Exists(archDiag.RenderedPngFullPath));

        // 2. Insert directly into report sections -> Chapter-based numbering produces Figure 3.1 and Figure 3.2!
        var fig1 = await h.FigureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(wsId, archSec.Id, archDiag.Id));
        var fig2 = await h.FigureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(wsId, dbSec.Id, erdDiag.Id));
        Assert.Equal("Figure 3.1", fig1.FigureNumberLabel);
        Assert.Equal("Figure 3.2", fig2.FigureNumberLabel);

        // Duplicate insertion of same diagram into same section is blocked!
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.FigureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(wsId, archSec.Id, archDiag.Id)));

        // Continuous numbering produces Figure 1 and Figure 2 + complete List of Figures
        var lofCont = await h.FigureSvc.BuildListOfFiguresAsync(wsId, FigureNumberingMode.Continuous);
        Assert.Equal("Figure 1", lofCont.Entries[0].FigureNumberLabel);
        Assert.Equal("Figure 2", lofCont.Entries[1].FigureNumberLabel);
        Assert.Contains("Figure 1: Layered Architecture of Skilite Scholar", lofCont.FormattedListText);

        // 3. Edit archDiag -> bumps to Rev 2 -> Manuscript Review detects Outdated Diagram Revision!
        var updatedArch = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            wsId, archDiag.Id, "Skilite System Architecture v2", DiagramType.SystemArchitecture, DiagramOrigin.Manual,
            DiagramLayoutDirection.LeftToRight, "Updated Layered Architecture",
            h.Renderer.CreateStarterTemplate(DiagramType.SystemArchitecture)));
        Assert.Equal(2, updatedArch.CurrentRevisionNumber);

        var review = await h.ReviewSvc.RunOfflineReviewAsync(wsId, ManuscriptReviewScope.FullManuscript);
        Assert.Contains(review.Findings, f => f.Category == "Outdated Diagram Revision");

        // 4. Dynamic sync updates linked figure in report to Rev 2 without creating duplicate figures!
        var syncedCount = await h.FigureSvc.SyncLinkedFiguresForDiagramAsync(wsId, archDiag.Id);
        Assert.Equal(1, syncedCount);
        var lofAfterSync = await h.FigureSvc.BuildListOfFiguresAsync(wsId);
        Assert.False(lofAfterSync.Entries.Single(e => e.Id == fig1.Id).IsOutdatedRevision);

        // 5. Deleting a diagram used in the report is blocked unless forceDeleteUsedInDocument = true
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.DiagramSvc.DeleteDiagramAsync(wsId, archDiag.Id, forceDeleteUsedInDocument: false));

        // 6. Revision history & restore work cleanly
        var revs = await h.DiagramSvc.ListRevisionsAsync(wsId, archDiag.Id);
        Assert.Equal(2, revs.Count);
        var restored = await h.DiagramSvc.RestoreRevisionAsync(wsId, archDiag.Id, revs.Last().Id);
        Assert.Equal(3, restored.CurrentRevisionNumber);
    }

    [Fact]
    public async Task AiDiagramGeneration_GuestManualAccessAndRestrictions_GuestTransfer_AndWorkspaceIsolation()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, guestWsId, guestDoc) = await SeedChapter3WorkspaceAsync(h, isGuest: true);
        var sec = guestDoc.Sections[0];

        // 1. Guest can create manual diagrams, insert into report, and export SVG/PNG offline
        var guestDiag = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            guestWsId, null, "Guest Use Case Diagram", DiagramType.UmlUseCase, DiagramOrigin.Manual,
            DiagramLayoutDirection.LeftToRight, "Guest Research Use Cases",
            h.Renderer.CreateStarterTemplate(DiagramType.UmlUseCase)));
        var guestFig = await h.FigureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(guestWsId, sec.Id, guestDiag.Id));
        Assert.Equal("Figure 3.1", guestFig.FigureNumberLabel);

        var (svg, png, defJson, _) = await h.DiagramSvc.ExportDiagramAssetsAsync(guestWsId, guestDiag.Id);
        Assert.Contains("<svg", svg);
        Assert.NotNull(png);
        Assert.Contains("UmlUseCase", defJson);

        // 2. Guest is strictly blocked from AI Diagram Generation with exact message
        var guestEx = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            h.DiagramSvc.GenerateAiDiagramPreviewAsync(new AiDiagramGenerationRequest(
                guestWsId, DiagramType.SystemArchitecture, UserAuthorizedExternalTransmission: true)));
        Assert.Equal(FeatureAccessPolicy.GuestAiRestrictionMessage, guestEx.Message);
        Assert.Equal(0, h.FakeAi.CallCount);

        // 3. Transfer guest workspace to a newly registered Starter researcher -> diagrams & figures survive!
        var starterId = Guid.NewGuid();
        await using (var db = h.DbFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount { Id = starterId, NormalizedPhoneNumber = "+233241234567", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var transfer = new GuestWorkspaceTransferService(h.DbFactory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);
        await transfer.TransferGuestWorkspacesToResearcherAsync(starterId);

        h.UserContext.SetAuthenticated(starterId, "+233241234567", "Kwame Boateng", "KB", null, Guid.NewGuid());
        Assert.Single(await h.DiagramSvc.ListForWorkspaceAsync(guestWsId));

        // 4. Starter researcher generates a validated AI diagram preview with academic explanation
        var aiPreview = await h.DiagramSvc.GenerateAiDiagramPreviewAsync(new AiDiagramGenerationRequest(
            guestWsId, DiagramType.SystemArchitecture, AiDiagramAction.GenerateDiagram, sec.Id,
            Instructions: "Show WPF, Application, and SQLite layers", UserAuthorizedExternalTransmission: true, IncludeAcademicExplanation: true));
        Assert.True(aiPreview.Succeeded);
        Assert.Equal(1, h.FakeAi.CallCount);
        Assert.Contains("Figure 3.1", aiPreview.SuggestedExplanation);
        Assert.Contains("<svg", aiPreview.SanitizedSvg);

        // 5. Researcher B cannot access Starter's diagrams
        h.UserContext.SetAuthenticated(Guid.NewGuid(), "+233209999999", "Other Researcher", "OR", null, Guid.NewGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.DiagramSvc.ListForWorkspaceAsync(guestWsId));
    }
}
