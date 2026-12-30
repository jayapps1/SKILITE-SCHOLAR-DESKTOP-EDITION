using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B6BAiCompletenessAndContinuationTests
{
    [Fact]
    public async Task Batch3_IncrementalCheckpointRetainsOriginalSelectionBeforeAnyTerminalProviderResponse()
    {
        using var scope = new IsolatedStorageScope();
        var ai = new Batch3RecordingAi((_, _, _) => throw new InvalidOperationException("Unexpected fallback"))
        {
            Stream = async (onDelta, ct) =>
            {
                await onDelta!(string.Join(" ", Enumerable.Repeat("Synthetic interrupted documentary analysis remains available.", 14)), ct);
                throw new InvalidOperationException("Synthetic termination before final response");
            }
        };
        var h = await WriterHarness.CreateAsync(scope, ai);
        var request = new SectionAiDraftRequest(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources,
            SelectedTextExcerpt: "Original selected passage with 12 participants.", UserAuthorizedExternalTransmission: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.DraftSvc.GenerateDraftPreviewAsync(request));
        var recovered = await h.DraftSvc.RecoverInterruptedDraftCheckpointAsync(h.WorkspaceId, h.Sec32Id);
        Assert.NotNull(recovered);
        Assert.Equal(request, recovered.GenerationRequest);
        Assert.NotEqual("recovered-checkpoint", recovered.ContextRevisionHash);
        Assert.Equal(AiUsageMeasurementKind.Unavailable, recovered.UsageMeasurementKind);
        Assert.Contains("Synthetic interrupted", recovered.GeneratedContent);
    }

    [Fact]
    public void Batch3_SelectedRevisionRetainsCanonicalCitationIdentityAndFormatting()
    {
        var anchor = Guid.NewGuid();
        StructuredInlineRun[] original = [new("Original claim "), new("[1]", Italic: true, CitationAnchorId: anchor), new(" remains qualified.")];
        var restored = SectionAiDraftService.RestoreSelectionCitationIdentities(original, 0, original.Sum(r => r.Text.Length),
            [new("Revised qualified claim [1].")]);
        var citation = Assert.Single(restored, r => r.CitationAnchorId.HasValue);
        Assert.Equal(anchor, citation.CitationAnchorId);
        Assert.True(citation.Italic);
        Assert.Equal("Revised qualified claim [1].", string.Concat(restored.Select(r => r.Text)));
    }

    [Theory]
    [InlineData("Revised claim without citation.")]
    [InlineData("Revised claim [1] and duplicated [1].")]
    public void Batch3_SelectedRevisionRejectsMissingOrDuplicatedCitationLabels(string revised)
    {
        StructuredInlineRun[] original = [new("Original claim "), new("[1]", CitationAnchorId: Guid.NewGuid())];
        Assert.Throws<InvalidOperationException>(() => SectionAiDraftService.RestoreSelectionCitationIdentities(original, 0,
            original.Sum(r => r.Text.Length), [new(revised)]));
    }

    [Fact]
    public void Batch3_EffectiveModelOutputCapIsNeverRaisedToTheDefaultMinimum()
    {
        var request = new SectionAiDraftRequest(Guid.NewGuid(), Guid.NewGuid(), TargetWordCount: 2000, MaxCumulativeOutputTokens: 80);
        Assert.Equal(80, SectionAiDraftService.ComputeMaxOutputTokens(request, SectionClassification.Methodology, modelMaxOutputTokens: 100));
        Assert.Equal(100, SectionAiDraftService.ComputeMaxOutputTokens(request with { MaxCumulativeOutputTokens = null }, SectionClassification.Methodology, modelMaxOutputTokens: 100));
    }

    [Fact]
    public async Task Batch3_CumulativeOutputLimitStopsAutomaticCallsAndRetainsInitialUsage()
    {
        using var scope = new IsolatedStorageScope();
        var ai = new Batch3RecordingAi((_, _, _) => Batch3Response("The planned documentary analysis will", AiCompletionStatus.OutputLimitReached));
        var h = await WriterHarness.CreateAsync(scope, ai);
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources,
            UserAuthorizedExternalTransmission: true, AutoContinueOnOutputLimit: true, MaxAutoContinuationAttempts: 3, MaxCumulativeOutputTokens: 20));
        Assert.Equal(1, ai.Calls);
        Assert.Equal(20, preview.OutputTokens);
        Assert.Equal(0, preview.ContinuationAttemptsUsed);
        Assert.Contains("documentary analysis", preview.GeneratedContent);
    }

    [Fact]
    public async Task Batch3_NoProgressContinuationStopsAutomaticLoopAndAccountsAttempt()
    {
        using var scope = new IsolatedStorageScope();
        const string text = "The planned documentary analysis will compare the approved institutional records and documented interpretations";
        var ai = new Batch3RecordingAi((_, _, _) => Batch3Response(text, AiCompletionStatus.OutputLimitReached));
        var h = await WriterHarness.CreateAsync(scope, ai);
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources,
            UserAuthorizedExternalTransmission: true, AutoContinueOnOutputLimit: true, MaxAutoContinuationAttempts: 3));
        Assert.Equal(2, ai.Calls);
        Assert.Equal(1, preview.ContinuationAttemptsUsed);
        Assert.Equal(1, preview.CurrentOperationContinuationAttempts);
        Assert.Equal(40, preview.OutputTokens);
        Assert.Equal(text, preview.GeneratedContent);
        Assert.True(preview.IsIncompleteOrTruncated);
    }

    [Fact]
    public async Task Batch3_RecoveryWriteFailureIsVisibleWithoutDiscardingThePartialPreview()
    {
        using var scope = new IsolatedStorageScope();
        var ai = new Batch3RecordingAi((_, _, _) => Batch3Response("The planned documentary analysis will", AiCompletionStatus.Interrupted));
        var h = await WriterHarness.CreateAsync(scope, ai, services => services.AddSingleton<IDraftGenerationCheckpointStore>(new Batch3FailingCheckpointStore()));
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources, UserAuthorizedExternalTransmission: true));
        Assert.False(preview.RecoveryDraftSaved);
        Assert.Contains("documentary analysis", preview.GeneratedContent);
        Assert.Contains(preview.MissingInformationWarnings, w => w.Contains("recovery", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Batch3_ProviderResultCannotCrossAResearcherSessionSwitch()
    {
        using var scope = new IsolatedStorageScope();
        ICurrentUserContext? user = null;
        var ai = new Batch3RecordingAi((_, _, _) => { user!.SetLocked(true); return Batch3Response("Private original-session output.", AiCompletionStatus.Completed); });
        var h = await WriterHarness.CreateAsync(scope, ai); user = h.User;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.DraftSvc.GenerateDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id,
            SourceScope: DraftSourceScope.NoSources, UserAuthorizedExternalTransmission: true)));
    }

    private sealed class Batch3FailingCheckpointStore : IDraftGenerationCheckpointStore
    {
        public Task SaveCheckpointAsync(DraftGenerationCheckpointDto checkpoint, CancellationToken cancellationToken = default) => throw new IOException("Synthetic disk write failure");
        public Task<DraftGenerationCheckpointDto?> GetLatestCheckpointAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default) => Task.FromResult<DraftGenerationCheckpointDto?>(null);
        public Task<IReadOnlyList<DraftGenerationCheckpointDto>> ListWorkspaceCheckpointsAsync(Guid workspaceId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DraftGenerationCheckpointDto>>([]);
        public Task ClearCheckpointAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task Batch3_ZeroAutomaticContinuationLimitMakesOnlyInitialCall()
    {
        using var scope = new IsolatedStorageScope();
        var ai = new Batch3RecordingAi((call, _, _) => Batch3Response(call == 1 ? "The planned documentary analysis will" : "examine the selected records.",
            call == 1 ? AiCompletionStatus.OutputLimitReached : AiCompletionStatus.Completed));
        var h = await WriterHarness.CreateAsync(scope, ai);
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources,
            UserAuthorizedExternalTransmission: true, AutoContinueOnOutputLimit: true, MaxAutoContinuationAttempts: 0));
        Assert.Equal(1, ai.Calls);
        Assert.Equal(0, preview.ContinuationAttemptsUsed);
    }

    [Fact]
    public async Task Batch3_ContinuationUsesCurrentMultidisciplinaryWorkspaceContext()
    {
        using var scope = new IsolatedStorageScope();
        var ai = new Batch3RecordingAi((call, _, _) => Batch3Response(call == 1 ? "The planned documentary analysis will" : "examine the selected records.",
            call == 1 ? AiCompletionStatus.OutputLimitReached : AiCompletionStatus.Completed));
        var h = await WriterHarness.CreateAsync(scope, ai);
        var request = new SectionAiDraftRequest(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources, UserAuthorizedExternalTransmission: true);
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(request);
        await h.DraftSvc.ContinueDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id, preview, request));
        Assert.Contains("multidisciplinary", ai.SystemPrompt!);
        Assert.Contains("WORKSPACE RESEARCH CONTEXT", ai.UserPrompt!);
        Assert.DoesNotContain("for computing and software engineering", ai.SystemPrompt!);
    }

    [Fact]
    public async Task Batch3_ContinuationRejectsMismatchedPreviewBeforeProviderCall()
    {
        using var scope = new IsolatedStorageScope();
        var ai = new Batch3RecordingAi((_, _, _) => Batch3Response("The planned documentary analysis will", AiCompletionStatus.OutputLimitReached));
        var h = await WriterHarness.CreateAsync(scope, ai);
        var request = new SectionAiDraftRequest(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources, UserAuthorizedExternalTransmission: true);
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(request);
        await Assert.ThrowsAsync<ArgumentException>(() => h.DraftSvc.ContinueDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id,
            preview with { WorkspaceId = Guid.NewGuid() }, request)));
        Assert.Equal(1, ai.Calls);
    }

    [Fact]
    public async Task Batch3_RecoveryRetainsCapturedVersionAfterResearcherEdits()
    {
        using var scope = new IsolatedStorageScope();
        var ai = new Batch3RecordingAi((_, _, _) => Batch3Response("The planned documentary analysis will", AiCompletionStatus.OutputLimitReached));
        var h = await WriterHarness.CreateAsync(scope, ai);
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources, UserAuthorizedExternalTransmission: true));
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec32Id))!;
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, h.Sec32Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", Runs: [new("Researcher edits must survive.")])]),
            "Researcher edits must survive.", section.ConcurrencyVersion));
        var recovered = await h.DraftSvc.RecoverInterruptedDraftCheckpointAsync(h.WorkspaceId, h.Sec32Id);
        Assert.Equal(preview.SectionConcurrencyVersionAtGeneration, recovered!.SectionConcurrencyVersionAtGeneration);
        Assert.Equal(preview.InputTokens, recovered.InputTokens);
        Assert.Equal(preview.OutputTokens, recovered.OutputTokens);
    }

    [Fact]
    public async Task Batch3_FailedContinuationPreservesContentAndAccountsReturnedUsage()
    {
        using var scope = new IsolatedStorageScope();
        var ai = new Batch3RecordingAi((call, _, _) => call == 1
            ? Batch3Response("The planned documentary analysis will", AiCompletionStatus.OutputLimitReached)
            : Batch3Response("", AiCompletionStatus.ProviderError, succeeded: false));
        var h = await WriterHarness.CreateAsync(scope, ai);
        var request = new SectionAiDraftRequest(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources, UserAuthorizedExternalTransmission: true);
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(request);
        var failed = await h.DraftSvc.ContinueDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id, preview, request));
        Assert.Equal(preview.GeneratedContent, failed.GeneratedContent);
        Assert.Equal(preview.InputTokens + 30, failed.InputTokens);
        Assert.Equal(1, failed.ContinuationAttemptsUsed);
        Assert.True(failed.IsIncompleteOrTruncated);
    }

    [Fact]
    public async Task Batch3_ProviderPartialFailureRemainsRecoverable()
    {
        using var scope = new IsolatedStorageScope();
        var ai = new Batch3RecordingAi((_, _, _) => Batch3Response("A valid partial documentary discussion remains available", AiCompletionStatus.Interrupted, succeeded: false));
        var h = await WriterHarness.CreateAsync(scope, ai);
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new(h.WorkspaceId, h.Sec32Id, SourceScope: DraftSourceScope.NoSources, UserAuthorizedExternalTransmission: true));
        Assert.Contains("valid partial documentary", preview.GeneratedContent);
        var restored = await h.DraftSvc.RecoverInterruptedDraftCheckpointAsync(h.WorkspaceId, h.Sec32Id);
        Assert.NotNull(restored);
        Assert.Equal(preview.GeneratedContent, restored.GeneratedContent);
    }

    private static AiGenerationResponse Batch3Response(string text, AiCompletionStatus status, bool succeeded = true) =>
        new(succeeded, Guid.NewGuid(), text, "synthetic-request", "synthetic-model", 30, 20, AiUsageMeasurementKind.Measured,
            .001m, null, 1, succeeded ? AiErrorCategory.None : AiErrorCategory.NetworkUnavailable,
            succeeded ? null : "Synthetic interrupted provider", DateTime.UtcNow, status,
            status == AiCompletionStatus.OutputLimitReached ? "length" : "stop");

    private sealed class Batch3RecordingAi(Func<int, string, string, AiGenerationResponse> response) : IAiGenerationService
    {
        public Func<Func<string, CancellationToken, Task>?, CancellationToken, Task<AiGenerationResponse>>? Stream { get; init; }
        public int Calls { get; private set; }
        public string? SystemPrompt { get; private set; }
        public string? UserPrompt { get; private set; }
        public Task<AiGenerationResponse> GenerateTextAsync(string systemInstruction, string userPrompt, Guid? workspaceId = null,
            string? modelOverride = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false,
            CancellationToken cancellationToken = default)
        {
            SystemPrompt = systemInstruction; UserPrompt = userPrompt;
            return Task.FromResult(response(++Calls, systemInstruction, userPrompt));
        }
        public Task<AiGenerationResponse> GenerateTextAsync(AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt,
            Guid? workspaceId = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default) =>
            GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);
        public Task<AiGenerationResponse> GenerateTextAsync(AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt,
            IReadOnlyList<AiImageAttachment>? imageAttachments, Guid? workspaceId = null, int? maxOutputTokens = null, float? temperature = null,
            bool expectJsonObject = false, CancellationToken cancellationToken = default) =>
            GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);
        public Task<AiGenerationResponse> GenerateTextStreamingAsync(AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt,
            IReadOnlyList<AiImageAttachment>? imageAttachments, Func<string, CancellationToken, Task>? onDelta, Guid? workspaceId = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default) =>
            Stream?.Invoke(onDelta, cancellationToken) ?? GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId,
                maxOutputTokens, temperature, expectJsonObject, cancellationToken);
    }
}
