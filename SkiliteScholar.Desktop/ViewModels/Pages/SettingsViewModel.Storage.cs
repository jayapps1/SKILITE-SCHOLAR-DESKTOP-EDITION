using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Cloud;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SettingsViewModel
{
    public ObservableCollection<DesktopCloudWorkspaceDto> CloudSyncedWorkspaces { get; } = [];
    public ObservableCollection<DesktopCloudBackupDto> CloudBackups { get; } = [];
    public ObservableCollection<CloudDeviceInfoDto> ConnectedCloudDevices { get; } = [];

    [ObservableProperty] public partial bool HasCloudStorageDashboard { get; set; }
    [ObservableProperty] public partial bool IsCloudSyncPaused { get; set; }
    [ObservableProperty] public partial string CloudStorageSummaryText { get; set; } = "Connect Skilite Cloud to view measured storage usage, workspaces, and backups.";
    [ObservableProperty] public partial string CloudStorageBreakdownText { get; set; } = "Active files: 0 B · Revisions: 0 B · Backups: 0 B · Pending reservations: 0 B";
    [ObservableProperty] public partial double CloudStorageUsagePercent { get; set; }
    [ObservableProperty] public partial string CloudStorageLastSyncText { get; set; } = "Never synchronized";
    [ObservableProperty] public partial string CloudStorageUnitAndSecurityNote { get; set; } = "Storage units use SI decimal GB (1 GB = 1,000,000,000 bytes). Local workspaces always remain accessible offline.";

    private async Task LoadCloudStorageDashboardAsync()
    {
        try
        {
            IsCloudSyncPaused = _desktopSyncService.IsSyncPaused;
            var dash = await _desktopSyncService.GetStorageDashboardAsync();
            if (dash is null)
            {
                HasCloudStorageDashboard = false;
                return;
            }

            HasCloudStorageDashboard = true;
            var q = dash.Quota;
            CloudStorageUsagePercent = q.UsagePercent;
            CloudStorageSummaryText =
                $"{q.PlanTier} · Used: {FormatSiBytes(q.TotalUsedBytes)} / {FormatSiBytes(q.AllocatedBytes)} ({q.UsagePercent:0.##}%) · Remaining: {FormatSiBytes(q.AvailableBytes)} — {q.StatusNotice}";
            CloudStorageBreakdownText =
                $"Active files: {FormatSiBytes(q.ActiveFilesBytes)} · Retained revisions: {FormatSiBytes(q.RetainedRevisionsBytes)} · Backups: {FormatSiBytes(q.BackupBytes)} · Pending reservations: {FormatSiBytes(q.ReservedBytes)}";
            CloudStorageUnitAndSecurityNote = $"{q.UnitNote} {dash.MalwareScannerDisclosure}";

            var last = dash.RecentSyncHistory.FirstOrDefault();
            CloudStorageLastSyncText = last is null
                ? "No cloud synchronization runs recorded yet."
                : $"Last sync: {last.CompletedUtc.ToLocalTime():yyyy-MM-dd HH:mm} ({last.Direction} · {(last.Succeeded ? "Succeeded" : last.ErrorSummary ?? "Failed")})";

            CloudSyncedWorkspaces.Clear();
            foreach (var w in dash.CloudWorkspaces) CloudSyncedWorkspaces.Add(w);

            CloudBackups.Clear();
            foreach (var b in dash.Backups) CloudBackups.Add(b);

            ConnectedCloudDevices.Clear();
            var devices = await _cloudAccountService.ListLinkedDevicesAsync();
            foreach (var d in devices) ConnectedCloudDevices.Add(d);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load Cloud Storage Dashboard.");
            HasCloudStorageDashboard = false;
        }
    }

    [RelayCommand]
    private async Task SyncAllCloudWorkspacesNowAsync()
    {
        IsCloudBusy = true;
        try
        {
            var outcomes = await _desktopSyncService.SyncAllEnabledWorkspacesAsync();
            var okCount = outcomes.Count(o => o.Succeeded);
            var conflictCount = outcomes.Count(o => o.ConflictDetected);
            _notifications.Show("Synchronization complete",
                $"Synced {okCount}/{outcomes.Count} enabled workspace(s)" + (conflictCount > 0 ? $" · {conflictCount} conflict(s) require review." : "."));
            await LoadCloudStorageDashboardAsync();
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private void TogglePauseCloudSync()
    {
        if (_desktopSyncService.IsSyncPaused)
        {
            _desktopSyncService.ResumeSync();
            IsCloudSyncPaused = false;
            _notifications.Show("Synchronization resumed", "Cloud workspace synchronization is active.");
        }
        else
        {
            _desktopSyncService.PauseSync();
            IsCloudSyncPaused = true;
            _notifications.Show("Synchronization paused", "Cloud synchronization is paused. Local edits remain safe.");
        }
    }

    [RelayCommand]
    private async Task DownloadCloudWorkspaceAsync(DesktopCloudWorkspaceDto? ws)
    {
        if (ws is null) return;
        IsCloudBusy = true;
        try
        {
            var localId = await _desktopSyncService.DownloadCloudWorkspaceAsLocalAsync(ws.CloudWorkspaceId);
            if (localId.HasValue)
            {
                _notifications.ShowSuccess("Workspace downloaded", $"Downloaded \"{ws.Title}\" as a synchronized local workspace.");
            }
            else
            {
                _notifications.ShowWarning("Download failed", "Could not download cloud workspace.");
            }
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task CreateBackupForCloudWorkspaceAsync(DesktopCloudWorkspaceDto? ws)
    {
        if (ws is null) return;
        IsCloudBusy = true;
        try
        {
            var backup = await _desktopSyncService.CreateCloudBackupAsync(ws.OriginLocalWorkspaceId);
            if (backup is not null)
            {
                _notifications.ShowSuccess("Cloud backup created", $"Immutable backup created for \"{ws.Title}\" ({FormatSiBytes(backup.TotalSizeBytes)}).");
                await LoadCloudStorageDashboardAsync();
            }
            else
            {
                _notifications.ShowWarning("Backup notice", "Could not create cloud backup (ensure workspace is synced and within quota).");
            }
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreCloudBackupAsNewAsync(DesktopCloudBackupDto? backup)
    {
        if (backup is null) return;
        var ok = await _dialogService.ConfirmAsync(
            "Restore backup as new workspace?",
            $"Restore immutable backup of \"{backup.WorkspaceTitleSnapshot}\" ({backup.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}) as a new cloud workspace?",
            "Restore as New Workspace",
            "Cancel");
        if (!ok) return;

        IsCloudBusy = true;
        try
        {
            var restored = await _desktopSyncService.RestoreBackupAsNewCloudWorkspaceAsync(backup.BackupId);
            if (restored is not null)
            {
                _notifications.ShowSuccess("Backup restored", $"Restored \"{restored.Title}\" safely.");
                await LoadCloudStorageDashboardAsync();
            }
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task RevokeConnectedDeviceAsync(CloudDeviceInfoDto? device)
    {
        if (device is null) return;
        var ok = await _dialogService.ConfirmAsync(
            "Revoke device connection?",
            $"Revoke Skilite Cloud access for \"{device.DeviceName}\"? That device will immediately lose cloud access.",
            "Revoke Device",
            "Cancel",
            isDestructive: true);
        if (!ok) return;

        if (await _cloudAccountService.RevokeDeviceAsync(device.ConnectionId))
        {
            _notifications.Show("Device revoked", $"Revoked access for \"{device.DeviceName}\".");
            await LoadCloudStorageDashboardAsync();
        }
    }

    private static string FormatSiBytes(long bytes)
    {
        if (bytes >= 1_000_000_000L) return $"{bytes / 1_000_000_000.0:0.##} GB";
        if (bytes >= 1_000_000L) return $"{bytes / 1_000_000.0:0.##} MB";
        if (bytes >= 1_000L) return $"{bytes / 1_000.0:0.##} KB";
        return $"{bytes} B";
    }
}
