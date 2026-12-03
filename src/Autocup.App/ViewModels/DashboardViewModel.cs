using System.Collections.ObjectModel;
using Autocup.App.Services;
using Autocup.Core.Abstractions;
using Autocup.Core.Models;
using Autocup.Core.Services;
using Autocup.Infrastructure.Hardware;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;

namespace Autocup.App.ViewModels;

public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly WindowsDriveWatcher _watcher;
    private readonly IngestionOrchestrator _orchestrator;
    private readonly IHistoryRepository _repository;
    private readonly PathTemplateEngine _pathEngine;
    private readonly SettingsService _settings;
    private readonly CardPromptNotificationService _toastService;
    private readonly DispatcherQueue _dispatcher;

    private CancellationTokenSource? _activeSessionCts;

    public ObservableCollection<RemovableDriveInfo> ConnectedDrives { get; } = [];
    public ObservableCollection<BackupSessionRecord> RecentSessions { get; } = [];

    [ObservableProperty] private RemovableDriveInfo? _selectedDrive;
    [ObservableProperty] private bool _isTransferring;
    [ObservableProperty] private string _statusHeadline = "Ready â€” Insert a memory card to begin";
    [ObservableProperty] private string _currentFileName = "â€”";
    [ObservableProperty] private double _progressPercentage;
    [ObservableProperty] private string _transferMetricsText = "0 / 0 files â€¢ 0.0 MB/s";

    public DashboardViewModel(
        WindowsDriveWatcher watcher,
        IngestionOrchestrator orchestrator,
        IHistoryRepository repository,
        PathTemplateEngine pathEngine,
        SettingsService settings,
        CardPromptNotificationService toastService)
    {
        _watcher = watcher;
        _orchestrator = orchestrator;
        _repository = repository;
        _pathEngine = pathEngine;
        _settings = settings;
        _toastService = toastService;
        _dispatcher = DispatcherQueue.GetForCurrentThread();

        _toastService.BackupApprovedForDrive += (_, driveLetter) =>
            _dispatcher.TryEnqueue(async () => await StartBackupForDriveLetterAsync(driveLetter));
    }

    public async Task InitializeAsync()
    {
        RefreshDrives();
        await RefreshRecentSessionsAsync();
    }

    public void OnCardInserted(object? sender, RemovableDriveInfo drive)
    {
        _dispatcher.TryEnqueue(async () =>
        {
            RefreshDrives();
            SelectedDrive = ConnectedDrives.FirstOrDefault(d => d.DriveLetter == drive.DriveLetter) ?? drive;

            var profile = await _repository.GetCardProfileAsync(drive.UniqueCardId, CancellationToken.None);
            if (profile is null)
            {
                await _repository.UpsertCardProfileAsync(new CardProfile
                {
                    UniqueCardId = drive.UniqueCardId,
                    DisplayName = drive.VolumeLabel
                }, CancellationToken.None);
            }

            if (profile?.FullAutoEnabled == true || !_settings.CurrentRules.PromptBeforeBackup)
            {
                await StartBackupAsync(drive);
            }
            else
            {
                var preview = _pathEngine.ResolveTargetDirectory(
                    _settings.CurrentRules.DefaultDestinationRoot,
                    _settings.CurrentRules.FolderTemplate,
                    _settings.CurrentRules.DateFormat,
                    DateTimeOffset.Now,
                    profile?.DisplayName ?? drive.VolumeLabel,
                    drive.UniqueCardId,
                    MediaCategory.Photo, ".ARW", 1, cameraType: drive.CameraType);
                _toastService.ShowCardInsertedPrompt(drive, preview);
                StatusHeadline = $"Card detected: {drive.DisplayHeader} â€” Click 'Scan / Backup Now' or confirm toast";
            }
        });
    }

    public void OnCardRemoved(object? sender, string driveLetter)
    {
        _dispatcher.TryEnqueue(RefreshDrives);
    }

    [RelayCommand]
    private void RefreshDrives()
    {
        ConnectedDrives.Clear();
        foreach (var d in _watcher.GetConnectedRemovableDrives())
            ConnectedDrives.Add(d);

        SelectedDrive ??= ConnectedDrives.FirstOrDefault();
    }

    [RelayCommand]
    private async Task BackupSelectedDriveAsync()
    {
        if (SelectedDrive is not null)
            await StartBackupAsync(SelectedDrive);
    }

    [RelayCommand]
    private void CancelActiveTransfer()
    {
        _activeSessionCts?.Cancel();
    }

    private async Task StartBackupForDriveLetterAsync(string driveLetter)
    {
        var drive = ConnectedDrives.FirstOrDefault(d =>
            string.Equals(d.DriveLetter, driveLetter, StringComparison.OrdinalIgnoreCase));
        if (drive is not null)
            await StartBackupAsync(drive);
    }

    private async Task StartBackupAsync(RemovableDriveInfo drive)
    {
        if (IsTransferring) return;

        IsTransferring = true;
        ProgressPercentage = 0;
        StatusHeadline = $"Backing up {drive.DisplayHeader}...";

        _activeSessionCts = new CancellationTokenSource();
        var linkedToken = _watcher.RegisterTransferCancellation(drive.DriveLetter, _activeSessionCts.Token);

        var progress = new Progress<TransferProgressUpdate>(update =>
        {
            CurrentFileName = string.IsNullOrEmpty(update.CurrentFileName) ? update.PhaseDescription : update.CurrentFileName;
            ProgressPercentage = update.TotalBytes > 0
                ? Math.Clamp((update.BytesCopied * 100d) / update.TotalBytes, 0, 100)
                : 0;
            TransferMetricsText = $"{update.ProcessedFiles} / {update.TotalFiles} files â€¢ {update.MegabytesPerSecond:F1} MB/s";
            StatusHeadline = update.PhaseDescription;
        });

        try
        {
            var result = await _orchestrator.ExecuteBackupAsync(drive, _settings.CurrentRules, progress, linkedToken);
            StatusHeadline = $"Session {result.Status}: {result.CopiedFiles} copied, {result.SkippedFiles} skipped, {result.RenamedFiles} renamed";
            ProgressPercentage = result.Status == SessionStatus.Completed ? 100 : ProgressPercentage;
        }
        finally
        {
            _watcher.UnregisterTransferCancellation(drive.DriveLetter);
            _activeSessionCts.Dispose();
            _activeSessionCts = null;
            IsTransferring = false;
            RefreshDrives();
            await RefreshRecentSessionsAsync();
        }
    }

    private async Task RefreshRecentSessionsAsync()
    {
        var recent = await _repository.SearchSessionsAsync(null, null, CancellationToken.None);
        RecentSessions.Clear();
        foreach (var item in recent.Take(4))
            RecentSessions.Add(item);
    }
}



