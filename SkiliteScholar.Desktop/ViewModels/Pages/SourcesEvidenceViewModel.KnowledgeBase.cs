using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Domain.Retrieval;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SourcesEvidenceViewModel
{
    public IReadOnlyList<RetrievalMode> RetrievalModeOptions { get; } = Enum.GetValues<RetrievalMode>();
    public IReadOnlyList<int> TopKOptions { get; } = [3, 5, 8, 10, 15];

    public ObservableCollection<EvidenceReferenceDto> RetrievedEvidence { get; } = [];
    public ObservableCollection<EmbeddingIndexJobDto> RecentIndexJobs { get; } = [];

    private CancellationTokenSource? _indexingCts;

    public bool IsKnowledgeBaseTab => ActiveTabIndex == 3;

    // Knowledge Base Statistics
    [ObservableProperty] public partial int KbEligibleSources { get; set; }
    [ObservableProperty] public partial int KbIndexedSources { get; set; }
    [ObservableProperty] public partial int KbUnindexedSources { get; set; }
    [ObservableProperty] public partial int KbMetadataOnlySources { get; set; }
    [ObservableProperty] public partial int KbReindexRequiredCount { get; set; }
    [ObservableProperty] public partial int KbActiveEmbeddings { get; set; }
    [ObservableProperty] public partial string KbVectorStorageText { get; set; } = "0 B";
    [ObservableProperty] public partial string KbModelSummary { get; set; } = "Not loaded";
    [ObservableProperty] public partial bool KbRequiresModelReindex { get; set; }

    // Indexing Progress
    [ObservableProperty] public partial bool IsIndexingKnowledgeBase { get; set; }
    [ObservableProperty] public partial string IndexingProgressText { get; set; } = string.Empty;

    // Semantic Retrieval Testing Panel
    [ObservableProperty] public partial string RetrievalQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial RetrievalMode SelectedRetrievalMode { get; set; } = RetrievalMode.Hybrid;
    [ObservableProperty] public partial int SelectedTopK { get; set; } = 5;
    [ObservableProperty] public partial string RetrievalStatusBanner { get; set; } = "Enter a research question to retrieve candidate academic passages with source provenance. Retrieved passages require academic judgment.";

    private async Task RefreshKnowledgeBaseAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        try
        {
            var status = await _embeddingIndexService.GetKnowledgeBaseStatusAsync(_loadedWorkspaceId.Value);
            KbEligibleSources = status.EligibleSources;
            KbIndexedSources = status.IndexedSources;
            KbUnindexedSources = status.UnindexedSources;
            KbMetadataOnlySources = status.MetadataOnlySources;
            KbReindexRequiredCount = status.SourcesRequiringReindex;
            KbActiveEmbeddings = status.TotalActiveEmbeddings;
            KbVectorStorageText = DashboardViewModel.FormatBytes(status.VectorStorageBytes);
            KbModelSummary = $"{status.ConfiguredProvider} · {status.ConfiguredEmbeddingModel} (rev {status.ConfiguredEmbeddingRevision})";
            KbRequiresModelReindex = status.RequiresReindexDueToModelChange;

            var jobs = await _embeddingIndexService.GetRecentJobsAsync(_loadedWorkspaceId.Value, take: 8);
            RecentIndexJobs.Clear();
            foreach (var j in jobs) RecentIndexJobs.Add(j);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load Knowledge Base stats.");
        }
    }

    [RelayCommand]
    private async Task IndexAllEligibleSourcesAsync() => await IndexSourcesWithConsentAsync(null);

    [RelayCommand]
    private async Task IndexSelectedSourceAsync()
    {
        if (SelectedSourceSummary is null)
        {
            _notifications.ShowWarning("No source selected", "Select an academic source in the Academic Sources tab first, or use 'Index All Eligible Sources'.");
            return;
        }
        await IndexSourcesWithConsentAsync([SelectedSourceSummary.Id]);
    }

    [RelayCommand]
    private void CancelKnowledgeBaseIndexing() => _indexingCts?.Cancel();

    private async Task IndexSourcesWithConsentAsync(IReadOnlyList<Guid>? sourceIds)
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;

        IndexingAuthorizationPreview preview;
        try
        {
            preview = await _embeddingIndexService.PreviewIndexingAsync(_loadedWorkspaceId.Value, sourceIds);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return;
        }

        if (preview.EligibleSourceCount == 0)
        {
            _notifications.Show("No eligible sources", "Import readable PDF, DOCX, TXT, or Markdown sources before indexing. Metadata-only references are excluded.");
            return;
        }

        if (!preview.HasApiKeyConfigured)
        {
            _notifications.ShowWarning("AI provider not configured", "Configure your personal OpenAI API key in Settings → AI Configuration before generating embeddings.");
            return;
        }

        var costLine = preview.EstimatedCostUsd.HasValue
            ? $"Estimated embedding cost: ~${preview.EstimatedCostUsd.Value:F5} ({preview.PricingNote})"
            : preview.PricingNote;

        var confirmed = await _dialogService.ConfirmAsync(
            "Authorize external embedding generation?",
            $"{preview.PrivacyDisclosure}\n\n" +
            $"Eligible sources: {preview.EligibleSourceCount}\n" +
            $"New chunks to embed: {preview.ChunksToEmbedCount} (~{preview.EstimatedNewTokens:N0} est. tokens)\n" +
            $"Unchanged chunks reused locally: {preview.ReusableChunkCount}\n" +
            $"{costLine}",
            "Authorize & Index",
            "Cancel");

        if (!confirmed) return;

        _indexingCts?.Cancel();
        _indexingCts = new CancellationTokenSource();
        IsIndexingKnowledgeBase = true;
        IndexingProgressText = "Starting embedding job…";

        try
        {
            var progress = new Progress<IndexingProgressUpdate>(p =>
            {
                IndexingProgressText = $"{p.CurrentStage} · Embedded: {p.ChunksEmbedded} · Reused: {p.ChunksReused} · Failed: {p.FailedChunks}";
            });

            var job = await _embeddingIndexService.IndexSourcesAsync(
                new IndexSourcesRequest(_loadedWorkspaceId.Value, UserAuthorizedExternalTransmission: true, SourceIds: sourceIds),
                progress,
                _indexingCts.Token);

            await RefreshKnowledgeBaseAsync();
            await SearchSourcesAsync();

            if (job.Status == Domain.Retrieval.EmbeddingIndexJobStatus.Completed)
            {
                _notifications.ShowSuccess("Indexing complete", $"Embedded {job.ChunksEmbedded} new chunk(s) and reused {job.ChunksReused} unchanged chunk(s).");
            }
            else
            {
                _notifications.ShowWarning($"Indexing finished: {job.Status}", job.ErrorSummary ?? $"Embedded {job.ChunksEmbedded}, failed {job.FailedChunks}.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Knowledge Base indexing failed.");
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsIndexingKnowledgeBase = false;
            IndexingProgressText = string.Empty;
        }
    }

    [RelayCommand]
    private async Task SearchKnowledgeBaseAsync()
    {
        if (!_loadedWorkspaceId.HasValue || string.IsNullOrWhiteSpace(RetrievalQuery))
        {
            RetrievalStatusBanner = "Enter a research question to search your workspace Knowledge Base.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            var response = await _semanticRetrievalService.RetrieveAsync(new RetrievalRequest(
                WorkspaceId: _loadedWorkspaceId.Value,
                Query: RetrievalQuery.Trim(),
                Mode: SelectedRetrievalMode,
                TopK: SelectedTopK));

            RetrievedEvidence.Clear();
            foreach (var item in response.Results) RetrievedEvidence.Add(item);

            RetrievalStatusBanner = !string.IsNullOrWhiteSpace(response.Notice)
                ? $"{response.Notice} ({response.Results.Count} passage(s), {response.DurationMs} ms)"
                : $"Retrieved {response.Results.Count} candidate passage(s) via {response.ExecutedMode} ({response.ModelIdentity}) in {response.DurationMs} ms. Candidate evidence requires academic judgment.";
        }, "Searching Knowledge Base…", "Could not execute knowledge base search.", _logger);
    }

    [RelayCommand]
    private void CopyEvidencePassage(EvidenceReferenceDto? item)
    {
        if (item is null) return;
        Clipboard.SetText($"\"{item.RetrievedPassage}\"\n— {item.SourceTitle} ({item.PublicationYear?.ToString() ?? "n.d."}), {item.LocationLabel}");
        _notifications.ShowSuccess("Copied", "Evidence passage and attribution copied to clipboard.");
    }

    [RelayCommand]
    private void CreateNoteFromEvidence(EvidenceReferenceDto? item)
    {
        if (item is null) return;
        SelectedNote = null;
        NoteTitle = $"Evidence: {item.SourceTitle}";
        NoteKind = Domain.Sources.ResearchNoteKind.DirectQuotation;
        NotePageOrLocation = item.LocationLabel;
        NoteQuotedPassage = item.RetrievedPassage;
        NoteContent = string.Empty;
        ActiveTabIndex = 2;
    }

    [RelayCommand]
    private void OpenEvidenceOriginalDocument(EvidenceReferenceDto? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.ManagedFileFullPath) || !File.Exists(item.ManagedFileFullPath))
        {
            _notifications.ShowWarning("File unavailable", "The original managed document file is not available on disk.");
            return;
        }

        try { Process.Start(new ProcessStartInfo(item.ManagedFileFullPath) { UseShellExecute = true }); }
        catch (Exception ex) { _notifications.ShowError("Cannot open file", ex.Message); }
    }
}
