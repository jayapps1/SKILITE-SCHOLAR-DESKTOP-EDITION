using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SkiliteScholar.Application.Writer;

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
        Description = Description
    };
}

/// <summary>
/// Phase 7A.1 Visual Attachments partial ViewModel for ResearchWriterViewModel.
/// Supports image upload, clipboard screenshot paste, Project Evidence reuse,
/// classification/usage options, offline figure insertion, and workspace/section isolation.
/// </summary>
public sealed partial class ResearchWriterViewModel
{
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

    private void ClearTemporaryVisualAttachments()
    {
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
        try
        {
            var items = await _visualAttachmentService.ListImageEvidenceForWorkspaceAsync(workspaceId);
            WorkspaceImageEvidence.Clear();
            foreach (var item in items) WorkspaceImageEvidence.Add(item);
        }
        catch { /* best-effort refresh */ }
    }

    [RelayCommand]
    private async Task UploadVisualAttachmentsAsync()
    {
        if (_workspaceContext.Current is null) return;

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
            var res = await _visualAttachmentService.ValidateAndStageFileAsync(_workspaceContext.Current.Id, file);
            if (!res.IsValid || res.Attachment is null)
            {
                _notifications.ShowWarning("Image rejected", res.ErrorMessage ?? $"Could not attach {Path.GetFileName(file)}.");
                continue;
            }
            StagedVisualAttachments.Add(new StagedVisualAttachmentItem(res.Attachment));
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

        var res = await _visualAttachmentService.StageClipboardPngAsync(_workspaceContext.Current.Id, ms.ToArray());
        if (!res.IsValid || res.Attachment is null)
        {
            _notifications.ShowWarning("Clipboard image rejected", res.ErrorMessage ?? "Could not stage clipboard image.");
            return;
        }

        StagedVisualAttachments.Add(new StagedVisualAttachmentItem(res.Attachment));
        UpdateVisualAttachmentSummary();
        _notifications.ShowSuccess("Clipboard image attached", $"Attached {res.Attachment.FileName} ({res.Attachment.WidthPx}×{res.Attachment.HeightPx}px).");
    }

    [RelayCommand]
    private async Task AttachSelectedProjectEvidenceImageAsync()
    {
        if (_workspaceContext.Current is null || SelectedEvidenceImage is null) return;
        var res = await _visualAttachmentService.ValidateAndStageFileAsync(_workspaceContext.Current.Id, SelectedEvidenceImage.FullLocalPath);
        if (!res.IsValid || res.Attachment is null)
        {
            _notifications.ShowWarning("Could not attach evidence image", res.ErrorMessage ?? "File unavailable.");
            return;
        }
        StagedVisualAttachments.Add(new StagedVisualAttachmentItem(res.Attachment with { Title = SelectedEvidenceImage.Title }));
        UpdateVisualAttachmentSummary();
    }

    [RelayCommand]
    private void RemoveVisualAttachment(StagedVisualAttachmentItem? item)
    {
        if (item is null) return;
        StagedVisualAttachments.Remove(item);
        UpdateVisualAttachmentSummary();
    }

    [RelayCommand]
    private void ClearVisualAttachments()
    {
        ClearTemporaryVisualAttachments();
    }

    [RelayCommand]
    private async Task SaveVisualToEvidenceLibraryAsync(StagedVisualAttachmentItem? item)
    {
        if (_workspaceContext.Current is null || item is null) return;
        await _visualAttachmentService.SaveAttachmentToProjectEvidenceAsync(_workspaceContext.Current.Id, item.ToDto(), SelectedSectionId);
        await RefreshWorkspaceImageEvidenceAsync(_workspaceContext.Current.Id);
        _notifications.ShowSuccess("Saved to Project Evidence", $"\"{item.FileName}\" is saved in this workspace's Project Evidence library.");
    }

    [RelayCommand]
    private async Task InsertVisualAsFigureNowAsync(StagedVisualAttachmentItem? item)
    {
        if (_workspaceContext.Current is null || !SelectedSectionId.HasValue || item is null) return;
        try
        {
            var anchor = await _visualAttachmentService.InsertVisualAttachmentAsFigureAsync(
                _workspaceContext.Current.Id,
                SelectedSectionId.Value,
                item.ToDto(),
                captionOverride: item.FigureCaption,
                academicExplanation: null,
                sourceAttributionOverride: item.SourceAttribution);

            await LoadSectionInternalAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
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
        if (_workspaceContext.Current is null || !SelectedSectionId.HasValue || CurrentAiPreview?.ProposedFigures is not { Count: > 0 }) return;

        var inserted = 0;
        foreach (var pf in CurrentAiPreview.ProposedFigures.Where(f => f.IsSelectedForInsertion))
        {
            var staged = StagedVisualAttachments.FirstOrDefault(a => a.Source.AttachmentId == pf.AttachmentId);
            if (staged is null) continue;
            try
            {
                await _visualAttachmentService.InsertVisualAttachmentAsFigureAsync(
                    _workspaceContext.Current.Id,
                    SelectedSectionId.Value,
                    staged.ToDto(),
                    captionOverride: pf.ProposedCaption,
                    academicExplanation: null,
                    sourceAttributionOverride: pf.SourceAttribution);
                inserted++;
            }
            catch (Exception ex)
            {
                _notifications.ShowWarning("Figure skipped", $"{pf.FileName}: {ex.Message}");
            }
        }

        if (inserted > 0)
        {
            await LoadSectionInternalAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
            _notifications.ShowSuccess("Figures inserted", $"Inserted {inserted} numbered academic figure(s) into the current section.");
        }
    }
}
