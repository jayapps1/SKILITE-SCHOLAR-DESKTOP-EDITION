using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class StagedVisualAttachmentItem : ObservableObject
{
    public DraftVisualAttachmentDto Source { get; }
    [ObservableProperty] public partial VisualEvidenceClassification Classification { get; set; }
    [ObservableProperty] public partial VisualEvidenceStatus EvidenceStatus { get; set; }
    [ObservableProperty] public partial VisualAttachmentUsageMode UsageMode { get; set; }
    [ObservableProperty] public partial string FigureCaption { get; set; }
    [ObservableProperty] public partial string SourceAttribution { get; set; }
    [ObservableProperty] public partial string Description { get; set; }
    [ObservableProperty] public partial string ProposedCaption { get; set; } = "";
    [ObservableProperty] public partial int? SuggestedFigurePlacementIndex { get; set; }
    [ObservableProperty] public partial int? FigureInsertionBlockIndex { get; set; }
    [RelayCommand] private void UseSuggestedCaption() { if (!string.IsNullOrWhiteSpace(ProposedCaption)) FigureCaption = ProposedCaption; }
    [RelayCommand] private void UseSuggestedPlacement() => FigureInsertionBlockIndex = SuggestedFigurePlacementIndex;

    public StagedVisualAttachmentItem(DraftVisualAttachmentDto source)
    {
        Source = source;
        Classification = source.Classification;
        EvidenceStatus = source.EvidenceStatus;
        UsageMode = source.UsageMode;
        FigureCaption = source.FigureCaption;
        SourceAttribution = source.SourceAttribution;
        Description = source.Description;
    }

    public string FileName => Source.FileName;
    public string FullLocalPath => Source.FullLocalPath;
    public bool HasPiiWarning => Source.ContainsPotentialPiiWarning;
    public string SizeDisplay => Source.SizeBytes >= 1024 * 1024
        ? $"{Source.SizeBytes / (1024.0 * 1024.0):F1} MB"
        : $"{Math.Max(1, Source.SizeBytes / 1024)} KB";

    public DraftVisualAttachmentDto ToDto() => Source with
    {
        Classification = Classification,
        EvidenceStatus = EvidenceStatus,
        UsageMode = UsageMode,
        FigureCaption = FigureCaption,
        SourceAttribution = SourceAttribution,
        Description = Description,
        FigureInsertionBlockIndex = FigureInsertionBlockIndex
    };
}

/// <summary>
/// Phase 7A.1 Visual Attachments partial ViewModel for ResearchWriterViewModel.
/// Supports image upload, clipboard screenshot paste, Project Evidence reuse,
/// classification/usage options, offline figure insertion, and workspace/section isolation.
/// </summary>
public sealed partial class ResearchWriterViewModel
{
    public sealed record FigurePlacementLocation(int? Index, string Label);
    public ObservableCollection<FigurePlacementLocation> FigurePlacementLocations { get; } = [];
    private SectionAiDraftPreviewDto? _visualProposalPreview;
    private readonly HashSet<Guid> _excludedVisualEvidenceIds = [];
    private void UpdateFigurePlacementLocations(ResearchDocumentSectionDetailDto section)
    {
        FigurePlacementLocations.Clear(); FigurePlacementLocations.Add(new(null, "At the end of this section"));
        for (var i = 0; i < section.Content.Blocks.Count; i++)
        {
            var block = section.Content.Blocks[i];
            var label = block.Runs is { Count: > 0 } ? string.Concat(block.Runs.Select(r => r.Text)) : block.Image?.AltText ?? block.BlockType;
            FigurePlacementLocations.Add(new(i, "Before: " + label[..Math.Min(65, label.Length)]));
        }
    }
    private void ShowVisualPlacementProposals(SectionAiDraftPreviewDto preview)
    {
        _visualProposalPreview = preview;
        foreach (var proposal in preview.ProposedFigures ?? [])
        {
            var staged = StagedVisualAttachments.FirstOrDefault(a => a.Source.AttachmentId == proposal.AttachmentId);
            if (staged is null) continue;
            staged.ProposedCaption = proposal.ProposedCaption; staged.SuggestedFigurePlacementIndex = proposal.ProposedBlockIndex;
        }
    }
    private void AdjustAcceptedFigureSuggestions(SectionAiDraftPreviewDto preview, DraftInsertionMode mode, StructuredSectionContent? prior)
    {
        if (_visualProposalPreview?.PreviewId != preview.PreviewId || prior is null) return;
        foreach (var staged in StagedVisualAttachments)
        {
            if (staged.SuggestedFigurePlacementIndex is not { } original) continue;
            var index = original;
            if (mode == DraftInsertionMode.AppendToSection) index += prior.Blocks.Count;
            else foreach (var position in prior.Blocks.Select((b, i) => (b, i)).Where(x => x.b.Image is not null).Select(x => x.i))
                if (position <= index) index++;
            if (staged.FigureInsertionBlockIndex == original) staged.FigureInsertionBlockIndex = index;
            staged.SuggestedFigurePlacementIndex = index;
        }
    }
    private readonly SkiliteScholar.Desktop.Services.VisualSectionSelection? _visualSectionSelection;
    private readonly System.Windows.Threading.Dispatcher _writerVisualDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    private long _writerVisualEpoch;
    private bool _writerVisualActive = true;
    private readonly record struct WriterVisualScope(Guid Workspace, Guid? Section, Guid? Owner, Guid? Session, long Epoch);
    private WriterVisualScope CaptureVisualScope() => new(_workspaceContext.Current?.Id ?? Guid.Empty, SelectedSectionId,
        _currentUser.ResearcherId, _currentUser.ActiveSessionId, _writerVisualEpoch);
    private bool VisualScopeCurrent(WriterVisualScope scope) => !_disposed && _writerVisualActive && scope.Epoch == _writerVisualEpoch
        && scope.Workspace != Guid.Empty && scope.Workspace == _workspaceContext.Current?.Id && scope.Section == SelectedSectionId
        && _currentUser.IsAuthenticated && !_currentUser.IsLocked && scope.Owner == _currentUser.ResearcherId && scope.Session == _currentUser.ActiveSessionId;
    private void ClearWriterVisualScope()
    {
        _writerVisualEpoch++; ClearTemporaryVisualAttachments(); WorkspaceImageEvidence.Clear(); SelectedEvidenceImage = null;
        FigurePlacementLocations.Clear(); WorkspaceDiagrams.Clear(); SectionFigures.Clear();
    }
    private void AddStagedVisual(DraftVisualAttachmentDto asset)
    {
        if (asset.LinkedEvidenceId is { } id) _excludedVisualEvidenceIds.Remove(id);
        if (StagedVisualAttachments.All(a => a.Source.ContentSha256 != asset.ContentSha256))
            StagedVisualAttachments.Add(new StagedVisualAttachmentItem(asset));
    }
    private async Task<DraftVisualAttachmentDto?> PrepareWriterVisualAsync(WriterVisualScope scope, DraftVisualAttachmentDto asset)
    {
        var evidence = await _visualAttachmentService.SaveAttachmentToProjectEvidenceAsync(scope.Workspace, asset, scope.Section);
        if (!VisualScopeCurrent(scope)) return null;
        try
        {
            var converted = await SkiliteScholar.Desktop.Services.VisualRepresentationPreparation.EnsureRasterRepresentationAsync(
                _visualAttachmentService, scope.Workspace, evidence, _workspaceStorage.GetWorkspaceRootPath(scope.Owner!.Value, scope.Workspace), asset);
            if (converted && VisualScopeCurrent(scope)) _notifications.Show("Compatible representation prepared", "A separate PNG will be used for document compatibility. The imported original and its hash are unchanged.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
        { if (VisualScopeCurrent(scope)) _notifications.ShowWarning("Original retained", "Compatible preview/export representation needs review: " + ex.Message); }
        return VisualScopeCurrent(scope) ? asset with { LinkedEvidenceId = evidence } : null;
    }
    public IReadOnlyList<VisualEvidenceClassification> VisualClassifications { get; } =
        Enum.GetValues<VisualEvidenceClassification>();

    public IReadOnlyList<VisualEvidenceStatus> VisualEvidenceStatuses { get; } =
        Enum.GetValues<VisualEvidenceStatus>();

    public IReadOnlyList<VisualAttachmentUsageMode> VisualUsageModes { get; } =
        Enum.GetValues<VisualAttachmentUsageMode>();

    public ObservableCollection<StagedVisualAttachmentItem> StagedVisualAttachments { get; } = [];
    public ObservableCollection<VisualEvidenceLibraryItemDto> WorkspaceImageEvidence { get; } = [];

    [ObservableProperty] public partial bool IsVisualAttachmentsExpanded { get; set; } = true;
    [ObservableProperty] public partial bool HasVisualAttachments { get; set; }
    [ObservableProperty] public partial bool HasAnyVisualPiiWarning { get; set; }
    [ObservableProperty] public partial string VisualAttachmentsHeader { get; set; } = "Visual Attachments (0)";
    [ObservableProperty] public partial VisualEvidenceLibraryItemDto? SelectedEvidenceImage { get; set; }

    private void ClearTemporaryVisualAttachments(bool resetExclusions = true)
    {
        if (resetExclusions) _excludedVisualEvidenceIds.Clear();
        _visualProposalPreview = null;
        StagedVisualAttachments.Clear();
        UpdateVisualAttachmentSummary();
    }

    private void UpdateVisualAttachmentSummary()
    {
        HasVisualAttachments = StagedVisualAttachments.Count > 0;
        HasAnyVisualPiiWarning = StagedVisualAttachments.Any(a => a.HasPiiWarning);
        VisualAttachmentsHeader = $"Visual Attachments ({StagedVisualAttachments.Count})";
    }

    private IReadOnlyList<DraftVisualAttachmentDto>? BuildVisualAttachmentDtos() =>
        StagedVisualAttachments.Count == 0
            ? null
            : StagedVisualAttachments.Select(a => a.ToDto()).ToList();

    private async Task RefreshWorkspaceImageEvidenceAsync(Guid workspaceId)
    {
        var scope = CaptureVisualScope();
        try
        {
            var items = await _visualAttachmentService.ListImageEvidenceForWorkspaceAsync(workspaceId);
            if (!VisualScopeCurrent(scope) || scope.Workspace != workspaceId) return;
            WorkspaceImageEvidence.Clear();
            foreach (var item in items) WorkspaceImageEvidence.Add(item);
        }
        catch { /* best-effort refresh */ }
    }

    [RelayCommand]
    private async Task UploadVisualAttachmentsAsync()
    {
        if (_workspaceContext.Current is null) return;
        var scope = CaptureVisualScope();

        var dlg = new OpenFileDialog
        {
            Title = "Upload Images or Diagrams (PNG, JPEG, WebP, BMP, TIFF, SVG)",
            Filter = "Images & Diagrams (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.tif;*.tiff;*.svg)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.tif;*.tiff;*.svg|All Files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;

        foreach (var file in dlg.FileNames)
        {
            if (!VisualScopeCurrent(scope)) return;
            var res = await _visualAttachmentService.ValidateAndStageFileAsync(scope.Workspace, file);
            if (!VisualScopeCurrent(scope)) return;
            if (!res.IsValid || res.Attachment is null)
            {
                _notifications.ShowWarning("Image rejected", res.ErrorMessage ?? $"Could not attach {Path.GetFileName(file)}.");
                continue;
            }
            var prepared = await PrepareWriterVisualAsync(scope, res.Attachment);
            if (prepared is null) return;
            AddStagedVisual(prepared);
            if (res.Warnings.Count > 0)
            {
                _notifications.Show("Image attached with notice", res.Warnings[0]);
            }
        }

        UpdateVisualAttachmentSummary();
    }

    [RelayCommand]
    private async Task PasteVisualFromClipboardAsync()
    {
        if (_workspaceContext.Current is null) return;
        var scope = CaptureVisualScope();
        if (!Clipboard.ContainsImage())
        {
            _notifications.ShowWarning("No image on clipboard", "Copy a screenshot or diagram image to the Windows clipboard first.");
            return;
        }

        var img = Clipboard.GetImage();
        if (img is null) return;

        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(img));
        encoder.Save(ms);

        var res = await _visualAttachmentService.StageClipboardPngAsync(scope.Workspace, ms.ToArray());
        if (!VisualScopeCurrent(scope)) return;
        if (!res.IsValid || res.Attachment is null)
        {
            _notifications.ShowWarning("Clipboard image rejected", res.ErrorMessage ?? "Could not stage clipboard image.");
            return;
        }

        var prepared = await PrepareWriterVisualAsync(scope, res.Attachment);
        if (prepared is null) return;
        AddStagedVisual(prepared);
        UpdateVisualAttachmentSummary();
        _notifications.ShowSuccess("Clipboard image attached", $"Attached {res.Attachment.FileName} ({res.Attachment.WidthPx}×{res.Attachment.HeightPx}px).");
    }

    [RelayCommand]
    private async Task AttachSelectedProjectEvidenceImageAsync()
    {
        if (_workspaceContext.Current is null || SelectedEvidenceImage is null) return;
        var scope = CaptureVisualScope(); var evidence = SelectedEvidenceImage;
        var res = await _visualAttachmentService.ValidateAndStageFileAsync(scope.Workspace, evidence.FullLocalPath,
            evidence.VisualMetadata?.Classification ?? VisualEvidenceClassification.OtherVisualEvidence,
            evidence.VisualMetadata?.EvidenceStatus ?? VisualEvidenceStatus.ProposedDesign);
        if (!VisualScopeCurrent(scope)) return;
        if (!res.IsValid || res.Attachment is null)
        {
            _notifications.ShowWarning("Could not attach evidence image", res.ErrorMessage ?? "File unavailable.");
            return;
        }
        var prepared = await PrepareWriterVisualAsync(scope, res.Attachment with { Title = evidence.Title });
        if (prepared is null) return;
        AddStagedVisual(prepared);
        UpdateVisualAttachmentSummary();
    }

    [RelayCommand]
    private void RemoveVisualAttachment(StagedVisualAttachmentItem? item)
    {
        if (item is null) return;
        if (item.Source.LinkedEvidenceId is { } id) _excludedVisualEvidenceIds.Add(id);
        StagedVisualAttachments.Remove(item);
        UpdateVisualAttachmentSummary();
    }

    [RelayCommand]
    private void ClearVisualAttachments()
    {
        foreach (var item in StagedVisualAttachments)
            if (item.Source.LinkedEvidenceId is { } id) _excludedVisualEvidenceIds.Add(id);
        ClearTemporaryVisualAttachments(resetExclusions: false);
    }

    [RelayCommand]
    private async Task SaveVisualToEvidenceLibraryAsync(StagedVisualAttachmentItem? item)
    {
        if (_workspaceContext.Current is null || item is null) return;
        var scope = CaptureVisualScope();
        await _visualAttachmentService.SaveAttachmentToProjectEvidenceAsync(scope.Workspace, item.ToDto(), scope.Section);
        if (!VisualScopeCurrent(scope)) return;
        await RefreshWorkspaceImageEvidenceAsync(scope.Workspace);
        _notifications.ShowSuccess("Saved to Project Evidence", $"\"{item.FileName}\" is saved in this workspace's Project Evidence library.");
    }

    [RelayCommand]
    private async Task InsertVisualAsFigureNowAsync(StagedVisualAttachmentItem? item)
    {
        if (_workspaceContext.Current is null || !SelectedSectionId.HasValue || item is null) return;
        var scope = CaptureVisualScope();
        try
        {
            var anchor = await _visualAttachmentService.InsertVisualAttachmentAsFigureAsync(
                scope.Workspace,
                scope.Section!.Value,
                item.ToDto(),
                captionOverride: item.FigureCaption,
                academicExplanation: null,
                sourceAttributionOverride: item.SourceAttribution);

            if (!VisualScopeCurrent(scope)) return;
            AdvanceStagedFigurePositions(item);
            await LoadSectionInternalAsync(scope.Workspace, scope.Section!.Value, preserveStagedVisuals: true);
            _notifications.ShowSuccess("Figure inserted", $"Inserted {anchor.FigureNumberLabel}: {anchor.Caption}");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not insert figure", ex.Message);
        }
    }

    [RelayCommand]
    private async Task InsertProposedFiguresFromPreviewAsync()
    {
        if (_workspaceContext.Current is null || !SelectedSectionId.HasValue || _visualProposalPreview?.ProposedFigures is not { Count: > 0 }) return;
        var scope = CaptureVisualScope();

        var inserted = 0;
        if (_visualProposalPreview.WorkspaceId != scope.Workspace || _visualProposalPreview.SectionId != scope.Section) return;
        foreach (var pf in _visualProposalPreview.ProposedFigures.Where(f => f.IsSelectedForInsertion))
        {
            if (!VisualScopeCurrent(scope)) return;
            var staged = StagedVisualAttachments.FirstOrDefault(a => a.Source.AttachmentId == pf.AttachmentId);
            if (staged is null) continue;
            try
            {
                await _visualAttachmentService.InsertVisualAttachmentAsFigureAsync(
                    scope.Workspace,
                    scope.Section!.Value,
                    staged.ToDto(),
                    captionOverride: staged.FigureCaption,
                    academicExplanation: null,
                    sourceAttributionOverride: staged.SourceAttribution);
                inserted++;
                AdvanceStagedFigurePositions(staged);
            }
            catch (Exception ex)
            {
                _notifications.ShowWarning("Figure skipped", $"{pf.FileName}: {ex.Message}");
            }
        }

        if (inserted > 0 && VisualScopeCurrent(scope))
        {
            await LoadSectionInternalAsync(scope.Workspace, scope.Section!.Value, preserveStagedVisuals: true);
            _notifications.ShowSuccess("Figures inserted", $"Inserted {inserted} numbered academic figure(s) into the current section.");
        }
    }

    private void AdvanceStagedFigurePositions(StagedVisualAttachmentItem inserted)
    {
        if (inserted.FigureInsertionBlockIndex is not { } position) return;
        foreach (var other in StagedVisualAttachments.Where(a => a != inserted))
        {
            if (other.FigureInsertionBlockIndex >= position) other.FigureInsertionBlockIndex++;
            if (other.SuggestedFigurePlacementIndex >= position) other.SuggestedFigurePlacementIndex++;
        }
    }
}
