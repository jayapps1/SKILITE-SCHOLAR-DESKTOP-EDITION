using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B6BAiCompletenessAndContinuationTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task Batch4_WriterVisionGateAndContinuationUseVerifiedOriginalWithoutDuplicateFigureProposals(bool vision, bool localOnly, bool requestExcluded)
    {
        using var scope = new IsolatedStorageScope(); var ai = new Batch4VisualAi();
        var profile = Batch4Profile(vision, "https://provider.example.invalid");
        var proxy = DispatchProxy.Create<IAiProviderProfileService, Batch4ProviderProxy>();
        ((Batch4ProviderProxy)(object)proxy).Profile = profile;
        var h = await WriterHarness.CreateAsync(scope, ai, services => services.AddSingleton(proxy));
        ((Batch4ProviderProxy)(object)proxy).Profile = profile with { ResearcherId = h.User.ResearcherId!.Value };
        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var figures = new DocumentFigureService(scope.ContextFactory, h.User, storage, TimeProvider.System);
        var visuals = new VisualAttachmentService(scope.ContextFactory, h.User, storage, figures, TimeProvider.System, NullLogger<VisualAttachmentService>.Instance);
        var renderer = new NativeDiagramRenderingEngine();
        var original = renderer.Render(renderer.CreateStarterTemplate(DiagramType.ConceptualFramework)).PngBytes!;
        var attachment = (await visuals.StageClipboardPngAsync(h.WorkspaceId, original)).Attachment! with
            { Description = "Two researcher-defined concepts; no empirical finding is asserted." };
        if (localOnly || requestExcluded)
        {
            var id = await visuals.SaveAttachmentToProjectEvidenceAsync(h.WorkspaceId, attachment, h.Sec32Id);
            await using var db = await scope.ContextFactory.CreateDbContextAsync();
            var evidence = await db.ProjectEvidenceItems.SingleAsync(e => e.Id == id);
            evidence.IncludeInAiContext = !localOnly;
            await db.SaveChangesAsync();
            attachment = attachment with { LinkedEvidenceId = id };
        }
        var request = new SectionAiDraftRequest(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources,
            UserAuthorizedExternalTransmission: true, PreferredProviderProfileId: profile.Id, ModelOverride: "synthetic-vision",
            VisualAttachments: [attachment], AutoContinueOnOutputLimit: false,
            ExcludedVisualEvidenceIds: requestExcluded ? [attachment.LinkedEvidenceId!.Value] : null);
        var originalManuscript = JsonSerializer.Serialize((await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec32Id))!.Content);
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(request);
        Assert.True(preview.Succeeded, preview.ErrorMessage);
        if (localOnly || requestExcluded) Assert.Empty(preview.ProposedFigures ?? []); else Assert.Single(preview.ProposedFigures!);
        var continued = await h.DraftSvc.ContinueDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id, preview, request));
        Assert.True(continued.Succeeded, continued.ErrorMessage);
        if (localOnly || requestExcluded) Assert.Empty(continued.ProposedFigures ?? []); else Assert.Single(continued.ProposedFigures!);
        Assert.Equal(2, ai.ImageRequests.Count);
        foreach (var images in ai.ImageRequests)
            if (vision && !localOnly && !requestExcluded) Assert.Equal(original, Convert.FromBase64String(Assert.Single(images!).Base64Data));
            else Assert.True(images is null || images.Count == 0);
        if (!vision)
        {
            Assert.Contains(preview.MissingInformationWarnings, warning => warning.Contains("unavailable or unverified", StringComparison.Ordinal));
            Assert.Contains("not transmitted", ai.LastPrompt, StringComparison.OrdinalIgnoreCase);
        }
        if (localOnly)
        {
            Assert.DoesNotContain(attachment.Description, ai.LastPrompt, StringComparison.Ordinal);
            Assert.Contains(preview.MissingInformationWarnings, warning => warning.Contains("privacy settings", StringComparison.Ordinal));
        }
        if (requestExcluded) Assert.DoesNotContain(attachment.Description, ai.LastPrompt, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllBytesAsync(attachment.FullLocalPath));
        Assert.Equal(originalManuscript, JsonSerializer.Serialize((await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec32Id))!.Content));
    }

    [Theory]
    [InlineData("http://localhost:11434", true)]
    [InlineData("http://127.0.0.1:11434", true)]
    [InlineData("https://remote.example.invalid", false)]
    [InlineData("http://localhost.example.invalid:11434", false)]
    public void Batch4_LocalAdapterNameDoesNotBypassConsentForRemoteDestinations(string url, bool expected) =>
        Assert.Equal(expected, AiProviderPrivacy.IsLoopbackOnly(Batch4Profile(false, url) with { AdapterKind = AiAdapterKind.OllamaLocal }));

    private static AiProviderProfileDto Batch4Profile(bool vision, string url)
    {
        var id = Guid.NewGuid();
        return JsonSerializer.Deserialize<AiProviderProfileDto>(JsonSerializer.Serialize(new
    {
        Id = id, ResearcherId = Guid.NewGuid(), ConnectionName = "Synthetic", ProviderPresetId = "synthetic",
        ProviderDisplayName = "Synthetic provider", AdapterKind = AiAdapterKind.OpenAiNative, BaseUrl = url,
        IsEnabled = true, IsDefaultGeneration = true, TimeoutSeconds = 30, MaxRequestTokens = 12_000, MaxConcurrentRequests = 1,
        Models = new[] { new AiModelDefinitionDto(Guid.NewGuid(), id, "synthetic-vision", "Synthetic model", true,
            true, true, false, false, vision, false, false, 12_000, 1000, null) }
    }))!;
    }

    public class Batch4ProviderProxy : DispatchProxy
    {
        public AiProviderProfileDto Profile { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IAiProviderProfileService.ListForCurrentResearcherAsync) => Task.FromResult<IReadOnlyList<AiProviderProfileDto>>([Profile]),
            nameof(IAiProviderProfileService.GetByIdAsync) => Task.FromResult<AiProviderProfileDto?>(Profile),
            _ when method.ReturnType == typeof(Task) => Task.CompletedTask,
            _ => throw new InvalidOperationException("Unexpected synthetic provider operation: " + method.Name)
        };
    }

    private sealed class Batch4VisualAi : IAiGenerationService
    {
        public List<IReadOnlyList<AiImageAttachment>?> ImageRequests { get; } = [];
        public string LastPrompt { get; private set; } = "";
        private Task<AiGenerationResponse> Respond(string prompt, IReadOnlyList<AiImageAttachment>? images)
        {
            LastPrompt = prompt; ImageRequests.Add(images);
            return Task.FromResult(Batch3Response(ImageRequests.Count == 1
                ? "The proposed model represents the researcher-defined concepts and"
                : "retains its documented limitations without asserting empirical causal effects.",
                ImageRequests.Count == 1 ? AiCompletionStatus.OutputLimitReached : AiCompletionStatus.Completed));
        }
        public Task<AiGenerationResponse> GenerateTextAsync(string systemInstruction, string userPrompt, Guid? workspaceId = null,
            string? modelOverride = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken ct = default) => Respond(userPrompt, null);
        public Task<AiGenerationResponse> GenerateTextAsync(AiExecutionRouteOverride? route, string system, string user,
            IReadOnlyList<AiImageAttachment>? imageAttachments, Guid? workspaceId = null, int? maxOutputTokens = null, float? temperature = null,
            bool expectJsonObject = false, CancellationToken cancellationToken = default) => Respond(user, imageAttachments);
        public Task<AiGenerationResponse> GenerateTextStreamingAsync(AiExecutionRouteOverride? route, string system, string user,
            IReadOnlyList<AiImageAttachment>? imageAttachments, Func<string, CancellationToken, Task>? onDelta, Guid? workspaceId = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default) => Respond(user, imageAttachments);
    }
}
