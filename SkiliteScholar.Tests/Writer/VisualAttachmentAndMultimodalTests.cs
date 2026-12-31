using System.Net;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.AI.Adapters;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Infrastructure.Literature;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Writer;

/// <summary>
/// Phase 7A.1 automated verification suite covering visual attachment validation,
/// clipboard staging, Project Evidence deduplication, workspace isolation,
/// provider-specific multimodal payload construction (OpenAI, Gemini, Anthropic, Ollama, Skilite Cloud),
/// offline numbered figure insertion, DOCX image embedding, round-trip figure identity,
/// quick commands (/image, /figure, /interface), and text-only regression.
/// </summary>
public sealed partial class VisualAttachmentAndMultimodalTests
{
    private static readonly byte[] ValidPngA = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly byte[] ValidPngB = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEklEQVR42mNk+M9QzwAEjDAGACcBA/+8+98PAAAAAElFTkSuQmCC");

    private sealed class CaptureHandler(string jsonResponse) : HttpMessageHandler
    {
        public string? LastRequestBody { get; private set; }
        public Uri? LastUri { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            LastRequestBody = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonResponse, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class FakeContextSvc : IResearchContextService
    {
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken ct = default)
        {
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Attendance Management System", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, [], [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_vis", assembled, []));
        }
        public string FormatReadablePreview(ResearchContextSnapshot snapshot) => "Context";
    }

    private sealed class FakeAiGen : IAiGenerationService
    {
        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken ct = default) =>
            Task.FromResult(new AiGenerationResponse(true, Guid.NewGuid(), "Text ok", "r1", "gpt-4o", 10, 10, AiUsageMeasurementKind.Estimated, 0m, null, 5, AiErrorCategory.None, null, DateTime.UtcNow));
    }

    private static async Task<(IsolatedStorageScope Scope, CurrentUserContext User, VisualAttachmentService VisualSvc, DocumentExportOrchestrator Orchestrator, DocxRoundTripService RoundTrip, Guid WorkspaceId, Guid SecondWorkspaceId, Guid SectionId)>
        CreateHarnessAsync()
    {
        var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            await initDb.Database.MigrateAsync();
        }

        var now = DateTime.UtcNow;
        var userId = Guid.NewGuid();
        var wsId = Guid.NewGuid();
        var ws2Id = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var secId = Guid.NewGuid();

        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = userId, NormalizedPhoneNumber = "+233201112233", Status = AccountStatus.Active, CreatedUtc = now, UpdatedUtc = now
            });
            db.Workspaces.AddRange(
                new Workspace
                {
                    Id = wsId, OwnerResearcherId = userId, Title = "Student Attendance Management System",
                    ShortDescription = "Phase 7A.1 visual test", ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                    ResearchMode = ResearchMode.Manual, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now
                },
                new Workspace
                {
                    Id = ws2Id, OwnerResearcherId = userId, Title = "Other Isolated Workspace",
                    ShortDescription = "Isolation check", ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                    ResearchMode = ResearchMode.Manual, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now
                });
            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId, WorkspaceId = wsId, Title = "Student Attendance Management System", CitationStyle = CitationStyleOption.APA,
                CreatedUtc = now, UpdatedUtc = now,
                Sections =
                [
                    new ResearchDocumentSection
                    {
                        Id = secId, ResearchDocumentId = docId, DisplayNumber = "3.1", Title = "Database Design",
                        DisplayOrder = 1, NestingLevel = 1, Classification = SectionClassification.DatabaseDesign,
                        StructuredContentJson = "{\"version\":1,\"blocks\":[{\"blockType\":\"paragraph\",\"alignment\":\"Justify\",\"runs\":[{\"text\":\"The database schema models students, courses, and attendance records.\"}]}]}",
                        PlainTextSnapshot = "The database schema models students, courses, and attendance records.",
                        WordCount = 10, CharacterCount = 69, CreatedUtc = now, UpdatedUtc = now
                    }
                ]
            });
            await db.SaveChangesAsync();
        }

        var user = new CurrentUserContext();
        user.SetAuthenticated(userId, "+233201112233", "Ama Boateng", "AB", null, Guid.NewGuid());
        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var figSvc = new DocumentFigureService(scope.ContextFactory, user, storage, TimeProvider.System);
        var tblSvc = new DocumentTableService(scope.ContextFactory, user, TimeProvider.System);
        var visualSvc = new VisualAttachmentService(scope.ContextFactory, user, storage, figSvc, TimeProvider.System, NullLogger<VisualAttachmentService>.Instance);

        var profileSvc = new DocumentExportProfileService(scope.ContextFactory, user, TimeProvider.System);
        var citFmt = new CitationFormattingEngine();
        var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, user, new ReferenceMetadataParser(), TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance);
        var policy = new FeatureAccessPolicy(user);
        var citSvc = new DocumentCitationService(scope.ContextFactory, user, refLib, citFmt, TimeProvider.System);
        var reviewSvc = new ManuscriptReviewService(scope.ContextFactory, user, policy, citSvc, new FakeContextSvc(), new FakeAiGen(), null!, TimeProvider.System, NullLogger<ManuscriptReviewService>.Instance);
        var versionSvc = new DocumentVersionService(scope.ContextFactory, user, null!, citSvc, TimeProvider.System, NullLogger<DocumentVersionService>.Instance);
        var compiler = new AcademicDocumentCompiler(scope.ContextFactory, user, profileSvc, figSvc, tblSvc, citFmt, refLib, reviewSvc, TimeProvider.System);
        var orchestrator = new DocumentExportOrchestrator(scope.ContextFactory, user, compiler, new AcademicDocxExporter(), new AcademicPdfExporter(), TimeProvider.System, NullLogger<DocumentExportOrchestrator>.Instance);
        var roundTrip = new DocxRoundTripService(scope.ContextFactory, user, versionSvc, TimeProvider.System, NullLogger<DocxRoundTripService>.Instance);

        return (scope, user, visualSvc, orchestrator, roundTrip, wsId, ws2Id, secId);
    }

    [Fact]
    public async Task Validation_AcceptsValidPngClipboardAndSafeSvg_RejectsCorruptDrawioOversizedAndScriptSvg()
    {
        var (scope, _, visualSvc, _, _, wsId, _, _) = await CreateHarnessAsync();
        using var _ = scope;

        // 1. Valid PNG
        var pngPath = Path.Combine(scope.RootDirectory, "er_diagram.png");
        await File.WriteAllBytesAsync(pngPath, ValidPngA);
        var okPng = await visualSvc.ValidateAndStageFileAsync(wsId, pngPath, VisualEvidenceClassification.EntityRelationshipDiagram);
        Assert.True(okPng.IsValid);
        Assert.NotNull(okPng.Attachment);
        Assert.Equal("image/png", okPng.Attachment!.MimeType);

        // 2. Valid clipboard PNG with PII privacy warning for ApplicationScreenshot
        var clip = await visualSvc.StageClipboardPngAsync(wsId, ValidPngB, "attendance_ui.png", VisualEvidenceClassification.ApplicationScreenshot);
        Assert.True(clip.IsValid);
        Assert.True(clip.Attachment!.ContainsPotentialPiiWarning);
        Assert.Contains(clip.Warnings, w => w.Contains("Privacy check", StringComparison.OrdinalIgnoreCase));

        // 3. Safe SVG accepted; scripted SVG rejected
        var safeSvg = Path.Combine(scope.RootDirectory, "arch.svg");
        await File.WriteAllTextAsync(safeSvg, "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"50\"><rect width=\"100\" height=\"50\"/></svg>");
        var okSvg = await visualSvc.ValidateAndStageFileAsync(wsId, safeSvg);
        Assert.True(okSvg.IsValid);

        var badSvg = Path.Combine(scope.RootDirectory, "xss.svg");
        await File.WriteAllTextAsync(badSvg, "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
        var rejSvg = await visualSvc.ValidateAndStageFileAsync(wsId, badSvg);
        Assert.False(rejSvg.IsValid);
        Assert.Contains("script", rejSvg.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 4. Native .drawio file gives clear PNG/SVG export instruction
        var drawioPath = Path.Combine(scope.RootDirectory, "schema.drawio");
        await File.WriteAllTextAsync(drawioPath, "<mxfile></mxfile>");
        var rejDrawio = await visualSvc.ValidateAndStageFileAsync(wsId, drawioPath);
        Assert.False(rejDrawio.IsValid);
        Assert.Contains("PNG or SVG", rejDrawio.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 5. Corrupted file rejected
        var corrupt = Path.Combine(scope.RootDirectory, "corrupt.png");
        await File.WriteAllTextAsync(corrupt, "NOT_PNG_BYTES");
        var rejCorrupt = await visualSvc.ValidateAndStageFileAsync(wsId, corrupt);
        Assert.False(rejCorrupt.IsValid);

        // 6. Oversized file (> 15 MB) rejected
        var huge = Path.Combine(scope.RootDirectory, "huge.png");
        await File.WriteAllBytesAsync(huge, new byte[VisualAttachmentService.MaxImageBytes + 1024]);
        var rejHuge = await visualSvc.ValidateAndStageFileAsync(wsId, huge);
        Assert.False(rejHuge.IsValid);
        Assert.Contains("15 MB", rejHuge.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EvidenceDeduplication_WorkspaceIsolation_OfflineFigureInsertion_AndDocxRoundTrip()
    {
        var (scope, _, visualSvc, orchestrator, roundTrip, wsId, ws2Id, secId) = await CreateHarnessAsync();
        using var _ = scope;

        var erPath = Path.Combine(scope.RootDirectory, "attendance_erd.png");
        await File.WriteAllBytesAsync(erPath, ValidPngA);

        var staged = await visualSvc.ValidateAndStageFileAsync(
            wsId, erPath,
            VisualEvidenceClassification.EntityRelationshipDiagram,
            VisualEvidenceStatus.ProposedDesign,
            VisualAttachmentUsageMode.AnalyzeExplainAndInsertFigure);
        Assert.True(staged.IsValid);
        var att = staged.Attachment!;

        // Save to Project Evidence twice -> deduplicates cleanly (same ID)
        var ev1 = await visualSvc.SaveAttachmentToProjectEvidenceAsync(wsId, att, secId);
        var ev2 = await visualSvc.SaveAttachmentToProjectEvidenceAsync(wsId, att, secId);
        Assert.Equal(ev1, ev2);

        // Re-staging the same file detects duplicate in evidence library
        var dupCheck = await visualSvc.ValidateAndStageFileAsync(wsId, erPath);
        Assert.True(dupCheck.IsDuplicateInEvidence);
        Assert.Equal(ev1, dupCheck.ExistingEvidenceId);

        // Workspace isolation: cannot save or insert ws1 attachment into ws2
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            visualSvc.SaveAttachmentToProjectEvidenceAsync(ws2Id, att));

        // Offline numbered figure insertion
        var anchor = await visualSvc.InsertVisualAttachmentAsFigureAsync(
            wsId, secId, att,
            captionOverride: "Entity Relationship Diagram of the Student Attendance Management System",
            academicExplanation: "The ER diagram defines Students, Courses, and AttendanceRecords linked via foreign keys.",
            sourceAttributionOverride: "Source: Researcher's design.");

        Assert.Contains("Figure", anchor.FigureNumberLabel);
        Assert.Equal("Entity Relationship Diagram of the Student Attendance Management System", anchor.Caption);

        // Export to Editable DOCX and verify original PNG image & caption & sk_fig_ round-trip bookmark are embedded!
        var outDocx = Path.Combine(scope.RootDirectory, "attendance_report.docx");
        var expRes = await orchestrator.ExportAsync(new DocumentExportRequest(
            wsId,
            new ExportCompilationRequest(wsId, ExportScopeKind.CompleteProject, IncludeCoverPage: false, IncludeTableOfContents: false),
            ExportFormat.Docx,
            outDocx,
            ConfirmProceedWithWarnings: true,
            ExportMode: DocxExportMode.EditableResearchDocument));
        Assert.True(expRes.Succeeded, expRes.ErrorMessage);

        using (var wdoc = WordprocessingDocument.Open(expRes.HistoryRecord!.FilePath, false))
        {
            Assert.NotEmpty(wdoc.MainDocumentPart!.ImageParts);
            var text = wdoc.MainDocumentPart.Document!.Body!.InnerText;
            Assert.Contains("Entity Relationship Diagram of the Student Attendance Management System", text);
            Assert.Contains("Source: Researcher's design.", text);
            var bms = wdoc.MainDocumentPart.Document.Body.Descendants<BookmarkStart>().Select(b => b.Name?.Value ?? "").ToList();
            Assert.Contains(bms, n => n.StartsWith("sk_fig_"));
        }

        // Round-trip analysis recognizes the inserted uploaded figure as Unchanged!
        var rtPreview = await roundTrip.AnalyzeForImportAsync(wsId, expRes.HistoryRecord!.FilePath);
        Assert.True(rtPreview.Validation.IsValid);
        Assert.Contains(rtPreview.FigureChanges, f => f.Status == "Unchanged" && f.Caption.Contains("Entity Relationship Diagram"));
    }

    [Fact]
    public async Task MultimodalAdapters_ConstructProviderSpecificImagePayloads_AndManagedCloudRejectsCleanly()
    {
        var base64 = Convert.ToBase64String(ValidPngA);
        var imgs = new[] { new AiImageAttachment("img_1", "erd.png", "image/png", base64, "[IMG-1]") };
        var reqWithImg = new AiGenerationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), AiOperationType.TextGeneration, "gpt-4o", "Sys", "Explain ER diagram", 400, 0.2f, false, imgs);
        var reqTextOnly = reqWithImg with { ImageAttachments = null };

        var profile = new AiProviderProfileDto(
            Guid.NewGuid(), Guid.NewGuid(), "Test", "openai", "OpenAI", AiAdapterKind.OpenAiNative, AiAuthMethod.BearerApiKey,
            "https://api.openai.com/v1", false, true, "sk-***", 30, 4096, 2, 100, 20m, true, true, true, false,
            AiConnectionStatus.ConnectionSuccessful, null, null, 1, []);

        // 1. OpenAI-Compatible multimodal payload (image_url data URI) + text-only regression
        var oaHandler = new CaptureHandler("{\"choices\":[{\"message\":{\"content\":\"ER explanation\"}}],\"model\":\"gpt-4o\"}");
        var oaAdapter = new OpenAiCompatibleAdapter(AiAdapterKind.OpenAiNative, TimeProvider.System, _ => new HttpClient(oaHandler));
        var oaRes = await oaAdapter.GenerateTextAsync(profile, "sk-test", reqWithImg, TimeSpan.FromSeconds(10));
        Assert.True(oaRes.Succeeded);
        Assert.Contains("\"image_url\"", oaHandler.LastRequestBody);
        Assert.Contains("data:image/png;base64,", oaHandler.LastRequestBody);

        await oaAdapter.GenerateTextAsync(profile, "sk-test", reqTextOnly, TimeSpan.FromSeconds(10));
        Assert.DoesNotContain("\"image_url\"", oaHandler.LastRequestBody);

        // 2. Gemini Native multimodal payload (canonical camelCase inlineData + mimeType)
        var gemHandler = new CaptureHandler("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Gemini ER explanation\"}]}}]}");
        var gemAdapter = new GeminiNativeAdapter(TimeProvider.System, _ => new HttpClient(gemHandler));
        var gemProfile = profile with { BaseUrl = "https://generativelanguage.googleapis.com/v1beta", AdapterKind = AiAdapterKind.GeminiNative };
        var gemRes = await gemAdapter.GenerateTextAsync(gemProfile, "g-key", reqWithImg with { ModelId = "gemini-2.5-flash" }, TimeSpan.FromSeconds(10));
        Assert.True(gemRes.Succeeded);
        Assert.Contains("\"inlineData\"", gemHandler.LastRequestBody);
        Assert.Contains("\"mimeType\":\"image/png\"", gemHandler.LastRequestBody);
        Assert.Contains(base64, gemHandler.LastRequestBody);

        // 3. Anthropic Native multimodal payload (source.type = base64)
        var antHandler = new CaptureHandler("{\"id\":\"msg_1\",\"content\":[{\"type\":\"text\",\"text\":\"Claude ER explanation\"}]}");
        var antAdapter = new AnthropicNativeAdapter(TimeProvider.System, _ => new HttpClient(antHandler));
        var antProfile = profile with { BaseUrl = "https://api.anthropic.com/v1", AdapterKind = AiAdapterKind.AnthropicNative };
        var antRes = await antAdapter.GenerateTextAsync(antProfile, "sk-ant", reqWithImg with { ModelId = "claude-sonnet-4-5" }, TimeSpan.FromSeconds(10));
        Assert.True(antRes.Succeeded);
        Assert.Contains("\"media_type\":\"image/png\"", antHandler.LastRequestBody);
        Assert.Contains(base64, antHandler.LastRequestBody);

        // 4. Ollama Local multimodal payload (images array)
        var ollHandler = new CaptureHandler("{\"message\":{\"content\":\"Ollama vision explanation\"}}");
        var ollAdapter = new OllamaLocalAdapter(TimeProvider.System, _ => new HttpClient(ollHandler));
        var ollProfile = profile with { BaseUrl = "http://localhost:11434", AllowInsecureLocalHttp = true, AdapterKind = AiAdapterKind.OllamaLocal };
        var ollRes = await ollAdapter.GenerateTextAsync(ollProfile, null, reqWithImg with { ModelId = "llava" }, TimeSpan.FromSeconds(10));
        Assert.True(ollRes.Succeeded);
        Assert.Contains("\"images\"", ollHandler.LastRequestBody);
        Assert.Contains(base64, ollHandler.LastRequestBody);

        // 5. Managed Skilite Cloud explicitly rejects images rather than silently stripping them
        var cloudAdapter = new SkiliteCloudManagedAdapter(null!);
        var cloudRes = await cloudAdapter.GenerateTextAsync(profile with { AdapterKind = AiAdapterKind.SkiliteCloudManaged }, "jwt-tok", reqWithImg, TimeSpan.FromSeconds(10));
        Assert.False(cloudRes.Succeeded);
        Assert.Contains("does not currently support image attachments", cloudRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 6. Visual quick commands registered
        var reg = new AcademicQuickCommandRegistry();
        var cmds = reg.GetAvailableCommands().Select(c => c.Command).ToList();
        Assert.Contains("/image", cmds);
        Assert.Contains("/figure", cmds);
        Assert.Contains("/interface", cmds);
    }
}
