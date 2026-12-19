using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Citations;

public sealed class UnifiedReferenceAndCitationEngineTests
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
        public string ContentToReturn { get; set; } = "Refined academic passage backed by [E1].";
        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(new AiGenerationResponse(
                true, Guid.NewGuid(), ContentToReturn, "req_1", modelOverride ?? "gpt-4o-mini",
                200, 80, AiUsageMeasurementKind.Estimated, 0.0004m, null, 30, AiErrorCategory.None, null, DateTime.UtcNow));
        }
    }

    private sealed class FakeContextSvc : IResearchContextService
    {
        public BuildResearchContextRequest? LastRequest { get; private set; }
        public IReadOnlyList<EvidenceReferenceDto> Evidence { get; set; } = [];
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            var ev = request.IncludeAcademicRetrieval ? Evidence : [];
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Test Workspace", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, ev, [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o-mini", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_1", assembled, []));
        }
        public string FormatReadablePreview(ResearchContextSnapshot snapshot) => "Context preview";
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

    private sealed class FakeSavedDrafts : ISavedResearchDraftService
    {
        public Task<IReadOnlyList<SavedResearchDraftDto>> ListAsync(Guid w, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedResearchDraftDto>>([]);
        public Task<SavedResearchDraftDto> SaveAsync(SaveResearchDraftRequest r, CancellationToken ct = default) =>
            Task.FromResult(new SavedResearchDraftDto(Guid.NewGuid(), r.WorkspaceId, null, null, r.TargetTemplateSectionId, r.Title, r.Content, r.ContextMode, r.ModelUsed, null, null, r.ProvisionalCitationsSummary, DateTime.UtcNow, DateTime.UtcNow));
        public Task DeleteAsync(Guid w, Guid id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Harness
    {
        public required IDbContextFactory<ScholarDbContext> DbFactory { get; init; }
        public required CurrentUserContext UserContext { get; init; }
        public required CitationFormattingEngine Formatter { get; init; }
        public required UnifiedReferenceLibraryService RefLibrary { get; init; }
        public required DocumentCitationService CitationSvc { get; init; }
        public required ResearchDocumentService DocSvc { get; init; }
        public required SectionAiDraftService DraftSvc { get; init; }
        public required FakeAiGen FakeAi { get; init; }
        public required FakeContextSvc FakeCtx { get; init; }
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
        var formatter = new CitationFormattingEngine();
        var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, userCtx, new ReferenceMetadataParser(), TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance);
        var citeSvc = new DocumentCitationService(scope.ContextFactory, userCtx, refLib, formatter, TimeProvider.System);
        var fakeAi = new FakeAiGen();
        var fakeCtx = new FakeContextSvc();
        var draftSvc = new SectionAiDraftService(
            scope.ContextFactory, userCtx, policy, docSvc, docSvc, fakeCtx,
            new CitationValidationService(), fakeAi, new FakeProviders(), new FakeSavedDrafts(),
            new AcademicQuickCommandRegistry(), TimeProvider.System, NullLogger<SectionAiDraftService>.Instance, citeSvc);

        return new Harness
        {
            DbFactory = scope.ContextFactory,
            UserContext = userCtx,
            Formatter = formatter,
            RefLibrary = refLib,
            CitationSvc = citeSvc,
            DocSvc = docSvc,
            DraftSvc = draftSvc,
            FakeAi = fakeAi,
            FakeCtx = fakeCtx,
            Storage = storage
        };
    }

    private static async Task<(Guid UserId, Guid WorkspaceId, ResearchDocumentDto Doc)> SeedWorkspaceAsync(Harness h, bool isGuest = false)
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
                Title = "Academic Citation & Writer Study",
                ShortDescription = "Software development research",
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
                Name = "Software Engineering Template",
                Origin = TemplateOrigin.Manual,
                Status = TemplateStatus.Active,
                Revision = 1,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchTemplateSections.AddRange(
                new ResearchTemplateSection { Id = Guid.NewGuid(), ResearchTemplateId = tplId, CustomNumberingPrefix = "1", Title = "Introduction", Classification = SectionClassification.Background, DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                new ResearchTemplateSection { Id = Guid.NewGuid(), ResearchTemplateId = tplId, CustomNumberingPrefix = "2", Title = "Literature Review", Classification = SectionClassification.LiteratureReview, DisplayOrder = 1, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now }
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
    public async Task ReferenceLibrary_ManualCrud_ImportBibTexRisEndNoteJson_AndExportBibTexRis()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, _) = await SeedWorkspaceAsync(h);

        // Manual creation + completeness scoring
        var manual = await h.RefLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Offline Retrieval Architectures for Academic Desktop Tools", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ama Mensah", "Mensah", "Ama")],
            PublicationYear: 2025, JournalOrConference: "Journal of Software Systems", Volume: "18", Issue: "2",
            PageRange: "101-120", Doi: "10.1000/jss.2025.01"));
        Assert.Equal(100, manual.Completeness.ScorePercent);
        Assert.True(manual.Completeness.IsComplete);

        // BibTeX import preview + commit
        var bibPath = Path.Combine(scope.RootDirectory, "sample.bib");
        await File.WriteAllTextAsync(bibPath, """
            @article{boateng2024,
              title = {Clean Architecture in Desktop Research Software},
              author = {Kwame Boateng and Kojo Asante},
              journal = {IEEE Software},
              year = {2024},
              volume = {41},
              number = {3},
              pages = {55-63},
              doi = {10.1109/ms.2024.100}
            }
            """);
        var bibPreview = await h.RefLibrary.PreviewImportFileAsync(wsId, bibPath);
        Assert.True(bibPreview.Succeeded);
        Assert.Equal("BibTeX", bibPreview.DetectedFormat);
        Assert.Equal(1, bibPreview.ValidCount);
        await h.RefLibrary.CommitImportAsync(wsId, bibPreview.Candidates, bibPreview.DetectedFormat);

        // Re-previewing the same BibTeX file marks it AlreadyInWorkspace
        var dupPreview = await h.RefLibrary.PreviewImportFileAsync(wsId, bibPath);
        Assert.Equal(1, dupPreview.AlreadyInWorkspaceCount);

        // EndNote tagged import
        var enwPath = Path.Combine(scope.RootDirectory, "sample.enw");
        await File.WriteAllTextAsync(enwPath, "%0 Conference Paper\n%T Deterministic Citation Engines\n%A Kofi Owusu\n%D 2023\n%J ICSE Proceedings\n");
        var enwPreview = await h.RefLibrary.PreviewImportFileAsync(wsId, enwPath);
        Assert.True(enwPreview.Succeeded);
        Assert.Equal("EndNote Tagged", enwPreview.DetectedFormat);
        await h.RefLibrary.CommitImportAsync(wsId, enwPreview.Candidates, enwPreview.DetectedFormat);

        // Structured JSON import
        var jsonPath = Path.Combine(scope.RootDirectory, "sample.json");
        await File.WriteAllTextAsync(jsonPath, """[{"title":"SQLite Vector Indexing","authors":["Efua Darko"],"year":2025,"journal":"Data Systems"}]""");
        var jsonPreview = await h.RefLibrary.PreviewImportFileAsync(wsId, jsonPath);
        Assert.True(jsonPreview.Succeeded);
        Assert.Equal("JSON", jsonPreview.DetectedFormat);
        await h.RefLibrary.CommitImportAsync(wsId, jsonPreview.Candidates, jsonPreview.DetectedFormat);

        // Export to BibTeX and RIS
        var exportedBib = await h.RefLibrary.ExportBibTeXAsync(wsId);
        var exportedRis = await h.RefLibrary.ExportRisAsync(wsId);
        Assert.Contains("Offline Retrieval Architectures", exportedBib);
        Assert.Contains("Clean Architecture in Desktop Research Software", exportedBib);
        Assert.Contains("TY  - JOUR", exportedRis);
        Assert.Contains("TI  - Deterministic Citation Engines", exportedRis);
    }

    [Fact]
    public async Task DuplicateDetectionAndLosslessMerge_PreservesCitations_AndPreventsSilentCitedDeletion()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc) = await SeedWorkspaceAsync(h);
        var sec1 = doc.Sections.First();

        var primary = await h.RefLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Distributed Academic Indexing", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ama Mensah", "Mensah", "Ama")], PublicationYear: 2025, Doi: "10.1000/dup.01"));

        var duplicate = await h.RefLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Distributed Academic Indexing (Duplicate Copy)", AcademicSourceType.JournalArticle,
            [], PublicationYear: 2025, JournalOrConference: "ACM Transactions", Doi: "https://doi.org/10.1000/dup.01"));

        // Cite the duplicate reference
        await h.CitationSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, sec1.Id, [duplicate.Id], Locator: "p. 12"));

        // Silent delete of cited reference MUST fail
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.RefLibrary.DeleteReferenceAsync(wsId, duplicate.Id, forceDeleteCited: false));

        // Detect duplicates via Normalized DOI & preview lossless merge
        var groups = await h.RefLibrary.DetectDuplicatesAsync(wsId);
        Assert.Single(groups);
        var preview = await h.RefLibrary.PreviewMergeAsync(wsId, primary.Id, [duplicate.Id]);
        Assert.Equal(1, preview.PreservedCitationsCount);

        // Merge preserves the citation on primary AND backfills JournalOrConference
        var merged = await h.RefLibrary.MergeReferencesAsync(wsId, primary.Id, [duplicate.Id]);
        Assert.True(merged.Succeeded);
        Assert.Equal(1, merged.ReassignedCitationsCount);

        var updatedPrimary = await h.RefLibrary.GetByIdAsync(wsId, primary.Id);
        Assert.Equal("ACM Transactions", updatedPrimary!.JournalOrConference);
        Assert.Equal(1, updatedPrimary.CitationUsageCount);
    }

    [Fact]
    public async Task CitationFormattingEngine_AndDynamicNumbering_RenumberOnReorder_StyleSwitch_AndMetadataUpdate()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc) = await SeedWorkspaceAsync(h);
        var sec1 = doc.Sections[0]; // Introduction (Order 0)
        var sec2 = doc.Sections[1]; // Literature Review (Order 1)

        var refA = await h.RefLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Alpha Systems Study", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ama Mensah", "Mensah", "Ama")], PublicationYear: 2024, JournalOrConference: "IEEE TSE"));
        var refB = await h.RefLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Beta Distributed Framework", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ama Mensah", "Mensah", "Ama")], PublicationYear: 2024, JournalOrConference: "ACM TOSEM"));
        var refUncited = await h.RefLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Uncited Background Paper", AcademicSourceType.Book,
            [new ReferenceAuthorInput("Kwame Boateng", "Boateng", "Kwame")], PublicationYear: 2022, Publisher: "Academic Press"));

        // Cite Ref B first in Section 1, then Ref A + repeated Ref B in Section 2
        await h.CitationSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, sec1.Id, [refB.Id], Locator: "p. 14"));
        await h.CitationSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, sec2.Id, [refA.Id, refB.Id]));

        // IEEE dynamic numbering: Ref B = [1], Ref A = [2] (first-occurrence order, NOT creation order!)
        var ieeeReport = await h.CitationSvc.BuildBibliographyReportAsync(wsId);
        Assert.Equal(2, ieeeReport.CitedReferences.Count);
        Assert.Single(ieeeReport.UncitedReferences);
        Assert.Equal(refUncited.Id, ieeeReport.UncitedReferences[0].Id);
        Assert.Equal(refB.Id, ieeeReport.CitedReferences[0].ReferenceId);
        Assert.Equal(1, ieeeReport.CitedReferences[0].AssignedNumber);
        Assert.Equal(refA.Id, ieeeReport.CitedReferences[1].ReferenceId);
        Assert.Equal(2, ieeeReport.CitedReferences[1].AssignedNumber);

        var sec1Anchors = await h.CitationSvc.ListSectionCitationsAsync(wsId, sec1.Id);
        Assert.Equal("[1, p. 14]", sec1Anchors[0].FormattedInTextLabel);

        // Reorder Section 2 ahead of Section 1 -> IEEE MUST recalculate Ref A = [1], Ref B = [2]!
        await using (var db = h.DbFactory.CreateDbContext())
        {
            var s1 = await db.ResearchDocumentSections.SingleAsync(s => s.Id == sec1.Id);
            var s2 = await db.ResearchDocumentSections.SingleAsync(s => s.Id == sec2.Id);
            s1.DisplayOrder = 1;
            s2.DisplayOrder = 0;
            await db.SaveChangesAsync();
        }

        var reorderedReport = await h.CitationSvc.BuildBibliographyReportAsync(wsId);
        Assert.Equal(refA.Id, reorderedReport.CitedReferences[0].ReferenceId);
        Assert.Equal(1, reorderedReport.CitedReferences[0].AssignedNumber);
        Assert.Equal(refB.Id, reorderedReport.CitedReferences[1].ReferenceId);
        Assert.Equal(2, reorderedReport.CitedReferences[1].AssignedNumber);

        // Switch style to APA 7th -> verifies same-author-same-year 2024a / 2024b disambiguation!
        var apaReport = await h.CitationSvc.SetDocumentCitationStyleAsync(wsId, CitationStyleOption.APA);
        Assert.Equal("a", apaReport.CitedReferences.Single(c => c.ReferenceId == refA.Id).YearSuffix);
        Assert.Equal("b", apaReport.CitedReferences.Single(c => c.ReferenceId == refB.Id).YearSuffix);
        Assert.Contains("(2024a)", apaReport.FormattedBibliographyText);
        Assert.Contains("(2024b)", apaReport.FormattedBibliographyText);

        // Harvard & Vancouver formatting verification
        var harvardReport = await h.CitationSvc.SetDocumentCitationStyleAsync(wsId, CitationStyleOption.Harvard);
        Assert.Contains("'Alpha Systems Study'", harvardReport.FormattedBibliographyText);
        var vancouverReport = await h.CitationSvc.SetDocumentCitationStyleAsync(wsId, CitationStyleOption.Vancouver);
        Assert.Contains("1. Mensah A.", vancouverReport.FormattedBibliographyText);

        // Updating reference metadata immediately updates bibliography
        await h.RefLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, refA.Id, "Alpha Systems Study (Revised Edition)", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ama Mensah", "Mensah", "Ama")], PublicationYear: 2024, JournalOrConference: "IEEE TSE"));
        var refreshed = await h.CitationSvc.BuildBibliographyReportAsync(wsId);
        Assert.Contains("Alpha Systems Study (Revised Edition)", refreshed.FormattedBibliographyText);
    }

    [Fact]
    public async Task AiDraftIntegration_SelectedSourceIsolation_SelectedTextEditing_AndCitationAnchorCreation()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc) = await SeedWorkspaceAsync(h);
        var sec = doc.Sections.First();

        var src = await h.RefLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Verified RAG Paper", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ama Mensah", "Mensah", "Ama")], PublicationYear: 2025));

        // 1. SelectedSourcesOnly with EMPTY selection MUST NOT silently search other workspace sources!
        await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sec.Id, SourceScope: DraftSourceScope.SelectedSourcesOnly, SelectedSourceIds: [], UserAuthorizedExternalTransmission: true));
        Assert.False(h.FakeCtx.LastRequest!.IncludeAcademicRetrieval);

        // 2. Accepted AI draft with validated [E1] converts into a structured DocumentCitationAnchor (0 extra credits!)
        var evId = Guid.NewGuid();
        h.FakeCtx.Evidence =
        [
            new EvidenceReferenceDto(evId, src.Id, Guid.NewGuid(), Guid.NewGuid(), src.Title, ["Mensah, A."], 2025,
                null, 5, "Section 2", "p. 5", "Supporting evidence text.", 0.92, 1.0, "Hybrid", "gpt-4o-mini", null)
        ];

        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sec.Id, SourceScope: DraftSourceScope.SelectedSourcesOnly, SelectedSourceIds: [src.Id], UserAuthorizedExternalTransmission: true));
        var callsBeforeApply = h.FakeAi.CallCount;

        await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(wsId, sec.Id, preview, DraftInsertionMode.AppendToSection));
        Assert.Equal(callsBeforeApply, h.FakeAi.CallCount); // 0 extra credits on apply!

        var bib = await h.CitationSvc.BuildBibliographyReportAsync(wsId);
        Assert.Single(bib.CitedReferences);
        Assert.Equal(src.Id, bib.CitedReferences[0].ReferenceId);

        // 3. Selected-Text Editing replaces ONLY the selected phrase and rejects stale selections
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, sec.Id,
            new StructuredSectionContent(1,
            [
                new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Intro sentence. Weak draft phrase here. Concluding sentence.")]),
                new StructuredBlock("table", "Left", TableRows: [new StructuredTableRow(["Col1", "Col2"])])
            ]),
            "Intro sentence. Weak draft phrase here. Concluding sentence.", ExpectedConcurrencyVersion: 2));

        h.FakeAi.ContentToReturn = "Stronger scholarly formulation.";
        var selPreview = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sec.Id, Action: SectionDraftAction.ImproveAcademicTone,
            SelectedTextExcerpt: "Weak draft phrase here.", UserAuthorizedExternalTransmission: true));

        // Stale excerpt that does not exist in section is rejected
        await Assert.ThrowsAsync<DocumentConcurrencyException>(() =>
            h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                wsId, sec.Id, selPreview, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true,
                OriginalSelectedTextToReplace: "Non-existent stale phrase")));

        // Valid excerpt replaces ONLY the selected text and preserves the untouched table block!
        var updated = await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            wsId, sec.Id, selPreview, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true,
            OriginalSelectedTextToReplace: "Weak draft phrase here."));
        Assert.Equal("Intro sentence. Stronger scholarly formulation. Concluding sentence.", updated.PlainTextSnapshot);
        Assert.Contains(updated.Content.Blocks, b => b.BlockType == "table");
    }

    [Fact]
    public async Task IsolationAndLifecycle_GuestManualCitations_GuestTransfer_WorkspaceIsolation_AndLockArchiveGuards()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, guestWsId, guestDoc) = await SeedWorkspaceAsync(h, isGuest: true);
        var sec = guestDoc.Sections.First();

        // Guest can create references, insert manual citations, and build bibliography completely offline
        var guestRef = await h.RefLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            guestWsId, null, "Guest Offline Paper", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Kojo Asante", "Asante", "Kojo")], PublicationYear: 2024));
        await h.CitationSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(guestWsId, sec.Id, [guestRef.Id]));

        var guestBib = await h.CitationSvc.BuildBibliographyReportAsync(guestWsId);
        Assert.Single(guestBib.CitedReferences);

        // Transfer guest workspace to a newly registered Starter researcher -> preserves references & citations!
        var starterId = Guid.NewGuid();
        await using (var db = h.DbFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount { Id = starterId, NormalizedPhoneNumber = "+233241234567", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var transfer = new GuestWorkspaceTransferService(h.DbFactory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);
        await transfer.TransferGuestWorkspacesToResearcherAsync(starterId);

        h.UserContext.SetAuthenticated(starterId, "+233241234567", "Kwame Boateng", "KB", null, Guid.NewGuid());
        var transferredBib = await h.CitationSvc.BuildBibliographyReportAsync(guestWsId);
        Assert.Single(transferredBib.CitedReferences);
        Assert.Equal(guestRef.Id, transferredBib.CitedReferences[0].ReferenceId);

        // Locked session blocks access
        h.UserContext.SetLocked(true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.RefLibrary.ListForWorkspaceAsync(guestWsId));
        h.UserContext.SetLocked(false);

        // Another researcher cannot access starter's workspace references
        h.UserContext.SetAuthenticated(Guid.NewGuid(), "+233209999999", "Intruder", "IN", null, Guid.NewGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.RefLibrary.ListForWorkspaceAsync(guestWsId));
    }
}
