using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Autocup.App.ViewModels;
using Autocup.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Autocup.App.Services;

public enum BackupJobState
{
    InProgress,
    Paused,
    Completed,
    Cancelled,
    Error
}

public sealed class BackupJobItem : INotifyPropertyChanged
{
    private readonly object _stateLock = new();
    private readonly List<string> _copiedFiles = [];
    private readonly HashSet<string> _createdDirs = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource<bool> _resumeTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finishedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private string _statusText = "Preparing...";
    private string _estimatedTimeText = "Estimating...";
    private string _metricsText = "0 / 0 files";
    private string _currentFileText = string.Empty;
    private double _progressPercentage;
    private BackupJobState _state = BackupJobState.InProgress;

    public BackupJobItem()
    {
        _resumeTcs.TrySetResult(true);
    }

    public string JobId { get; } = Guid.NewGuid().ToString("N");
    public required string DeviceId { get; init; }
    public required string DeviceTitle { get; init; }
    public string DestinationRoot { get; set; } = @"D:\Backups";
    public CancellationTokenSource CancellationSource { get; } = new();

    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    public string EstimatedTimeText
    {
        get => _estimatedTimeText;
        set { _estimatedTimeText = value; OnPropertyChanged(); }
    }

    public string MetricsText
    {
        get => _metricsText;
        set { _metricsText = value; OnPropertyChanged(); }
    }

    public string CurrentFileText
    {
        get => _currentFileText;
        set { _currentFileText = value; OnPropertyChanged(); }
    }

    public double ProgressPercentage
    {
        get => _progressPercentage;
        set { _progressPercentage = value; OnPropertyChanged(); }
    }

    public BackupJobState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            if (!IsActive)
            {
                _finishedTcs.TrySetResult();
            }
            NotifyStateChanged();
        }
    }

    public bool IsActive => _state is BackupJobState.InProgress or BackupJobState.Paused;
    public bool IsPaused => _state == BackupJobState.Paused;
    public bool IsCancelledOrError => _state is BackupJobState.Cancelled or BackupJobState.Error;
    public string PauseButtonText => _state == BackupJobState.Paused ? "Resume" : "Pause";

    public Visibility EtaVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ActiveControlsVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RemoveVisibility => IsActive ? Visibility.Collapsed : Visibility.Visible;

    public Brush ProgressBrush => ResolveWinUI3Brush(_state);

    // Solid colored button backgrounds & high-contrast foregrounds
    public Brush PauseButtonBackground => _state == BackupJobState.Paused
        ? new SolidColorBrush(Color.FromArgb(0xFF, 0x10, 0x7C, 0x10))  // WinUI 3 Success Green
        : new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xB9, 0x00)); // WinUI 3 Caution Yellow

    public Brush PauseButtonForeground => _state == BackupJobState.Paused
        ? new SolidColorBrush(Colors.White)
        : new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A));

    public Brush CancelButtonBackground => new SolidColorBrush(Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C)); // WinUI 3 Critical Red
    public Brush CancelButtonForeground => new SolidColorBrush(Colors.White);

    public void RefreshThemeBrushes()
    {
        OnPropertyChanged(nameof(ProgressBrush));
        OnPropertyChanged(nameof(PauseButtonBackground));
        OnPropertyChanged(nameof(PauseButtonForeground));
        OnPropertyChanged(nameof(CancelButtonBackground));
        OnPropertyChanged(nameof(CancelButtonForeground));
    }

    public void RecordCopiedFile(string filePath)
    {
        lock (_stateLock)
        {
            _copiedFiles.Add(filePath);
        }
    }

    public void RecordCreatedDirectory(string dirPath)
    {
        lock (_stateLock)
        {
            _createdDirs.Add(dirPath);
        }
    }

    public void TogglePause()
    {
        lock (_stateLock)
        {
            if (_state == BackupJobState.InProgress)
            {
                _resumeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _state = BackupJobState.Paused;
                _statusText = "Paused";
                OnPropertyChanged(nameof(StatusText));
                NotifyStateChanged();
            }
            else if (_state == BackupJobState.Paused)
            {
                _state = BackupJobState.InProgress;
                _statusText = "Resuming...";
                OnPropertyChanged(nameof(StatusText));
                NotifyStateChanged();
                _resumeTcs.TrySetResult(true);
            }
        }
    }

    public bool PauseForConfirmation()
    {
        lock (_stateLock)
        {
            if (_state == BackupJobState.Paused)
                return true;

            if (_state == BackupJobState.InProgress)
            {
                _resumeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _state = BackupJobState.Paused;
                NotifyStateChanged();
            }
            return false;
        }
    }

    public void ResumeAfterConfirmation(bool wasAlreadyPaused)
    {
        if (wasAlreadyPaused)
            return;

        lock (_stateLock)
        {
            if (_state == BackupJobState.Paused)
            {
                _state = BackupJobState.InProgress;
                NotifyStateChanged();
                _resumeTcs.TrySetResult(true);
            }
        }
    }

    public void ReleasePauseForCancel()
    {
        lock (_stateLock)
        {
            _resumeTcs.TrySetResult(false);
        }
    }

    public Task WaitIfPausedAsync(CancellationToken ct)
    {
        Task waitTask;
        lock (_stateLock)
        {
            waitTask = _resumeTcs.Task;
        }
        return waitTask.IsCompleted ? Task.CompletedTask : waitTask.WaitAsync(ct);
    }

    public Task WaitForStopAsync() => _finishedTcs.Task;

    public int DeleteCopiedArtifacts()
    {
        List<string> filesToDelete;
        List<string> dirsToClean;
        lock (_stateLock)
        {
            filesToDelete = [.. _copiedFiles];
            dirsToClean = [.. _createdDirs.OrderByDescending(d => d.Length)];
            _copiedFiles.Clear();
        }

        int deletedCount = 0;
        foreach (var file in filesToDelete)
        {
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                    deletedCount++;
                }
            }
            catch { }
        }

        string rootNormalized = DestinationRoot.TrimEnd('\\');
        foreach (var dir in dirsToClean)
        {
            try
            {
                var current = dir;
                while (!string.IsNullOrEmpty(current) &&
                       !string.Equals(current.TrimEnd('\\'), rootNormalized, StringComparison.OrdinalIgnoreCase) &&
                       Directory.Exists(current) &&
                       !Directory.EnumerateFileSystemEntries(current).Any())
                {
                    Directory.Delete(current);
                    current = Path.GetDirectoryName(current);
                }
            }
            catch { }
        }

        return deletedCount;
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(IsCancelledOrError));
        OnPropertyChanged(nameof(PauseButtonText));
        OnPropertyChanged(nameof(EtaVisibility));
        OnPropertyChanged(nameof(ActiveControlsVisibility));
        OnPropertyChanged(nameof(RemoveVisibility));
        OnPropertyChanged(nameof(ProgressBrush));
        OnPropertyChanged(nameof(PauseButtonBackground));
        OnPropertyChanged(nameof(PauseButtonForeground));
    }

    private static Brush ResolveWinUI3Brush(BackupJobState state) => state switch
    {
        BackupJobState.Paused => ResolveBrushByKey("SystemFillColorCautionBrush", Colors.Gold),
        BackupJobState.Cancelled or BackupJobState.Error => ResolveBrushByKey("SystemFillColorCriticalBrush", Colors.IndianRed),
        BackupJobState.Completed => ResolveBrushByKey("SystemFillColorSuccessBrush", Colors.LimeGreen),
        _ => ResolveBrushByKey("AccentFillColorDefaultBrush", Colors.DodgerBlue)
    };

    private static Brush ResolveBrushByKey(string key, Color fallback)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var res) == true && res is Brush brush)
            return brush;
        return new SolidColorBrush(fallback);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class MultiBackupManager
{
    private sealed class SpeedEstimator
    {
        private double _emaBytesPerSec;
        private long _lastWindowBytes;
        private double _lastWindowSec;

        public (double DisplayMbps, string EtaText) Update(long copiedBytes, long totalBytes, double elapsedSec)
        {
            if (elapsedSec < 0.35 || copiedBytes < 256 * 1024)
            {
                return (0.0, "Estimating...");
            }

            double deltaSec = elapsedSec - _lastWindowSec;
            if (deltaSec >= 0.45)
            {
                long deltaBytes = copiedBytes - _lastWindowBytes;
                double instantRate = deltaBytes / deltaSec;
                _emaBytesPerSec = _emaBytesPerSec <= 0
                    ? copiedBytes / elapsedSec
                    : (0.30 * instantRate) + (0.70 * _emaBytesPerSec);

                _lastWindowBytes = copiedBytes;
                _lastWindowSec = elapsedSec;
            }
            else if (_emaBytesPerSec <= 0)
            {
                _emaBytesPerSec = copiedBytes / elapsedSec;
            }

            double displayMbps = _emaBytesPerSec / (1024.0 * 1024.0);
            long remainingBytes = Math.Max(0, totalBytes - copiedBytes);
            if (_emaBytesPerSec <= 1024)
            {
                return (displayMbps, "Estimating...");
            }

            double etaSeconds = remainingBytes / _emaBytesPerSec;
            return (displayMbps, FormatEta(etaSeconds));
        }

        public static string FormatEta(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                return "Estimating...";
            if (seconds < 1.0)
                return "< 1s left";

            var ts = TimeSpan.FromSeconds(Math.Ceiling(seconds));
            if (ts.TotalHours >= 1)
                return $"{(int)ts.TotalHours}h {ts.Minutes:D2}m left";
            if (ts.TotalMinutes >= 1)
                return $"{ts.Minutes}m {ts.Seconds:D2}s left";
            return $"{ts.Seconds}s left";
        }
    }

    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".heif", ".tif", ".tiff", ".webp",
        ".arw", ".cr2", ".cr3", ".nef", ".nrw", ".raf", ".dng", ".orf", ".rw2", ".pef", ".srw"
    };

    private static readonly HashSet<string> VideoAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mxf", ".avi", ".mkv", ".mts", ".m2ts", ".insv", ".lrv", ".360",
        ".wav", ".mp3", ".aac", ".flac", ".m4a"
    };

    public ObservableCollection<BackupJobItem> ActiveJobs { get; } = [];

    public Func<DetectedDeviceItem, Task<bool>>? ConfirmEjectDeviceAsync { get; set; }

    public bool StartBackup(DetectedDeviceItem device, DispatcherQueue dispatcher)
    {
        if (ActiveJobs.Any(j => j.IsActive && string.Equals(j.DeviceId, device.Id, StringComparison.OrdinalIgnoreCase)))
            return false;

        var job = new BackupJobItem
        {
            DeviceId = device.Id,
            DeviceTitle = device.DisplayName,
            StatusText = "Scanning storage size...",
            EstimatedTimeText = "Scanning...",
            MetricsText = "0 / 0 files • 0.0 MB/s"
        };

        ActiveJobs.Insert(0, job);
        _ = Task.Run(() => ExecuteBackupAsync(device, job, dispatcher));
        return true;
    }

    public void TogglePauseJob(BackupJobItem? job) => job?.TogglePause();

    public async Task CancelJobAsync(BackupJobItem? job, bool deleteCopiedFiles, DispatcherQueue dispatcher)
    {
        if (job is not { IsActive: true })
            return;

        dispatcher.TryEnqueue(() => job.StatusText = "Cancelling...");
        job.ReleasePauseForCancel();
        try { job.CancellationSource.Cancel(); } catch { }

        await job.WaitForStopAsync();

        if (deleteCopiedFiles)
        {
            int deleted = await Task.Run(job.DeleteCopiedArtifacts);
            dispatcher.TryEnqueue(() =>
            {
                job.StatusText = deleted > 0
                    ? $"Cancelled • Deleted {deleted} copied file(s)"
                    : "Cancelled • Copied files deleted";
                job.CurrentFileText = string.Empty;
            });
        }
        else
        {
            dispatcher.TryEnqueue(() =>
            {
                job.StatusText = "Cancelled • Copied files kept";
            });
        }
    }

    public void RemoveJob(BackupJobItem? job)
    {
        if (job is { IsActive: false })
        {
            ActiveJobs.Remove(job);
        }
    }

    public void ClearFinishedJobs()
    {
        for (int i = ActiveJobs.Count - 1; i >= 0; i--)
        {
            if (!ActiveJobs[i].IsActive)
                ActiveJobs.RemoveAt(i);
        }
    }

    public void RefreshAllThemeBrushes()
    {
        foreach (var job in ActiveJobs)
        {
            job.RefreshThemeBrushes();
        }
    }

    /// <summary>
    /// Guarantees lowercase 'mm' (minutes) in folder date formats is always normalized to uppercase 'MM' (months).
    /// </summary>
    public static string NormalizeDateFormat(string? rawFormat)
    {
        if (string.IsNullOrWhiteSpace(rawFormat))
            return "yyyy-MM-dd";

        string trimmed = rawFormat.Trim();

        // Replace lowercase 'mm' when used alongside year/day tokens (d, dd, yy, yyyy)
        if (Regex.IsMatch(trimmed, @"(?<![A-Za-z])mm(?![A-Za-z])"))
        {
            trimmed = Regex.Replace(trimmed, @"(?<![A-Za-z])mm(?![A-Za-z])", "MM");
        }

        // Validate that DateTime.ToString succeeds cleanly
        try
        {
            _ = DateTime.Now.ToString(trimmed);
            return trimmed;
        }
        catch
        {
            return "yyyy-MM-dd";
        }
    }

    private static T ReadRule<T>(object rules, T fallback, params string[] propertyNames)
    {
        var type = rules.GetType();
        foreach (var name in propertyNames)
        {
            var prop = type.GetProperty(name);
            if (prop?.GetValue(rules) is T value)
                return value;
        }
        return fallback;
    }

    private async Task ExecuteBackupAsync(DetectedDeviceItem device, BackupJobItem job, DispatcherQueue dispatcher)
    {
        var services = ((App)Application.Current).Host.Services;
        var settings = services.GetRequiredService<SettingsService>();
        var rules = settings.CurrentRules;

        string destRoot = string.IsNullOrWhiteSpace(rules.DefaultDestinationRoot)
            ? @"D:\Backups"
            : Path.GetFullPath(rules.DefaultDestinationRoot);
        job.DestinationRoot = destRoot;

        string folderTemplate = string.IsNullOrWhiteSpace(rules.FolderTemplate)
            ? @"{date}\{camera}\{card_name}\{media_type}"
            : rules.FolderTemplate;

        string rawDateFormat = ReadRule(rules, "yyyy-MM-dd", "DateFormat", "SelectedDateFormat");
        string dateFormat = NormalizeDateFormat(rawDateFormat);

        var mode = ReadRule(rules, default(BackupMode), "BackupMode", "Mode", "SelectedBackupMode");
        var dupPolicy = ReadRule(rules, DuplicatePolicy.Skip, "DuplicatePolicy", "SelectedDuplicatePolicy");
        bool verifyChecksum = rules.VerifyChecksum;
        var ct = job.CancellationSource.Token;

        try
        {
            if (device.IsMtp)
            {
                await ExecuteMtpBackupAsync(device, job, destRoot, folderTemplate, dateFormat, dispatcher, ct);
                return;
            }

            string sourceRoot = Path.GetFullPath(device.RootPath!);
            if (destRoot.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase) ||
                sourceRoot.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Destination folder cannot be inside the source device.");
            }

            // 1. Scan all matching media files and calculate total byte size first
            var files = EnumerateMediaFiles(sourceRoot, mode);
            int totalFiles = files.Count;
            long totalBytes = files.Sum(f => f.Length);

            if (totalFiles == 0)
            {
                dispatcher.TryEnqueue(() =>
                {
                    job.StatusText = "No matching media files found";
                    job.MetricsText = "0 / 0 files";
                    job.ProgressPercentage = 100;
                    job.State = BackupJobState.Completed;
                });
                return;
            }

            long copiedBytes = 0;
            int processedFiles = 0;
            int copiedCount = 0;
            int skippedCount = 0;
            var estimator = new SpeedEstimator();
            var sw = Stopwatch.StartNew();

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWithStopwatchAsync(job, sw, ct);

                string mediaFolder = PhotoExtensions.Contains(file.Extension) ? "Photos" : "Videos";
                DateTime captureTime = file.LastWriteTime.Year >= 2000 ? file.LastWriteTime : DateTime.Now;
                string dateStamp = captureTime.ToString(dateFormat);

                string relDir = folderTemplate
                    .Replace("{date}", SanitizePathSegment(dateStamp), StringComparison.OrdinalIgnoreCase)
                    .Replace("{camera}", SanitizePathSegment(device.GearLabel), StringComparison.OrdinalIgnoreCase)
                    .Replace("{card_name}", SanitizePathSegment(device.VolumeLabel), StringComparison.OrdinalIgnoreCase)
                    .Replace("{media_type}", mediaFolder, StringComparison.OrdinalIgnoreCase);

                string targetDir = Path.Combine(destRoot, relDir);
                Directory.CreateDirectory(targetDir);
                job.RecordCreatedDirectory(targetDir);
                string targetPath = Path.Combine(targetDir, file.Name);

                if (File.Exists(targetPath))
                {
                    var existingInfo = new FileInfo(targetPath);
                    bool exactSizeMatch = existingInfo.Length == file.Length;
                    bool exactContentMatch = exactSizeMatch && (!verifyChecksum || await VerifySha256Async(file.FullName, targetPath, ct));

                    if (dupPolicy == DuplicatePolicy.Skip && exactContentMatch)
                    {
                        processedFiles++;
                        skippedCount++;
                        copiedBytes += file.Length;
                        UpdateProgress(dispatcher, job, estimator, processedFiles, totalFiles, copiedBytes, totalBytes, sw.Elapsed.TotalSeconds, $"Skipped {file.Name}");
                        continue;
                    }

                    // Never overwrite or skip a different-sized/different-hash file: auto-increment suffix
                    string baseName = Path.GetFileNameWithoutExtension(file.Name);
                    int counter = 1;
                    while (File.Exists(targetPath))
                    {
                        targetPath = Path.Combine(targetDir, $"{baseName}_{counter}{file.Extension}");
                        counter++;
                    }
                }

                UpdateProgress(dispatcher, job, estimator, processedFiles, totalFiles, copiedBytes, totalBytes, sw.Elapsed.TotalSeconds, $"Copying {file.Name}");

                // Atomic write via .autocup.tmp staging + flush + size/SHA-256 verification before rename
                await CopyFileAtomicallyAsync(
                    file,
                    targetPath,
                    verifyChecksum,
                    job,
                    sw,
                    ct,
                    delta =>
                    {
                        copiedBytes += delta;
                        UpdateProgress(dispatcher, job, estimator, processedFiles, totalFiles, copiedBytes, totalBytes, sw.Elapsed.TotalSeconds, $"Copying {file.Name}");
                    },
                    () => dispatcher.TryEnqueue(() => job.StatusText = $"Verifying {file.Name}..."));

                job.RecordCopiedFile(targetPath);
                processedFiles++;
                copiedCount++;
                UpdateProgress(dispatcher, job, estimator, processedFiles, totalFiles, copiedBytes, totalBytes, sw.Elapsed.TotalSeconds, file.Name);
            }

            double finalMbps = sw.Elapsed.TotalSeconds > 0.1
                ? (copiedBytes / (1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds
                : 0;
            string doneSummary = skippedCount > 0
                ? $"Completed • {copiedCount} copied, {skippedCount} skipped"
                : $"Completed • {copiedCount} files";

            dispatcher.TryEnqueue(() =>
            {
                job.StatusText = doneSummary;
                job.MetricsText = $"{totalFiles} / {totalFiles} files • {finalMbps:F1} MB/s";
                job.CurrentFileText = $"Saved to {destRoot}";
                job.ProgressPercentage = 100;
                job.State = BackupJobState.Completed;

                try
                {
                    var historyVm = services.GetService<HistoryViewModel>();
                    historyVm?.SearchCommand.Execute(null);
                }
                catch { }
            });

            // Always-on-top eject confirmation popup over any active application
            if (device.IsRemovableDrive && ConfirmEjectDeviceAsync is not null)
            {
                bool shouldEject = await ConfirmEjectDeviceAsync(device);
                if (shouldEject)
                {
                    bool ejected = TryEjectDrive(sourceRoot);
                    dispatcher.TryEnqueue(() =>
                    {
                        job.StatusText = ejected
                            ? $"{doneSummary} • Safely ejected"
                            : $"{doneSummary} • Eject skipped (drive busy)";
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
            dispatcher.TryEnqueue(() =>
            {
                job.StatusText = "Cancelled";
                job.State = BackupJobState.Cancelled;
            });
        }
        catch (Exception ex)
        {
            dispatcher.TryEnqueue(() =>
            {
                job.StatusText = $"Error: {ex.Message}";
                job.State = BackupJobState.Error;
            });
        }
    }

    private static async Task CopyFileAtomicallyAsync(
        FileInfo sourceFile,
        string finalDestPath,
        bool verifyChecksum,
        BackupJobItem job,
        Stopwatch sw,
        CancellationToken ct,
        Action<long> onBytesCopied,
        Action onVerifying)
    {
        string tempPath = $"{finalDestPath}.{Guid.NewGuid():N}.autocup.tmp";
        const int bufferSize = 1024 * 1024;

        try
        {
            using var srcSha = verifyChecksum ? SHA256.Create() : null;
            using var dstSha = verifyChecksum ? SHA256.Create() : null;

            await using (var srcStream = new FileStream(sourceFile.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous))
            await using (var dstStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize, FileOptions.Asynchronous))
            {
                byte[] buffer = new byte[bufferSize];
                int read;
                while ((read = await srcStream.ReadAsync(buffer, ct)) > 0)
                {
                    await WaitWithStopwatchAsync(job, sw, ct);
                    srcSha?.TransformBlock(buffer, 0, read, null, 0);
                    await dstStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    onBytesCopied(read);
                }

                await dstStream.FlushAsync(ct);
                dstStream.Flush(flushToDisk: true);
            }

            await WaitWithStopwatchAsync(job, sw, ct);

            // Mandatory byte-length integrity check
            var tempInfo = new FileInfo(tempPath);
            if (!tempInfo.Exists || tempInfo.Length != sourceFile.Length)
            {
                throw new IOException($"Incomplete copy detected for {sourceFile.Name} ({tempInfo.Length} / {sourceFile.Length} bytes).");
            }

            // Optional SHA-256 read-back verification
            if (verifyChecksum && srcSha is not null && dstSha is not null)
            {
                onVerifying();
                srcSha.TransformFinalBlock([], 0, 0);
                await using var verifyStream = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
                byte[] dstHash = await dstSha.ComputeHashAsync(verifyStream, ct);
                if (srcSha.Hash is null || !srcSha.Hash.SequenceEqual(dstHash))
                {
                    throw new IOException($"SHA-256 checksum mismatch on {sourceFile.Name}.");
                }
            }

            // Atomic commit to final destination filename
            File.Move(tempPath, finalDestPath, overwrite: false);

            // Preserve original camera capture timestamp
            try
            {
                File.SetLastWriteTimeUtc(finalDestPath, sourceFile.LastWriteTimeUtc);
            }
            catch { }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch { }
        }
    }

    private static async Task WaitWithStopwatchAsync(BackupJobItem job, Stopwatch sw, CancellationToken ct)
    {
        if (!job.IsPaused)
            return;

        sw.Stop();
        try
        {
            await job.WaitIfPausedAsync(ct);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                sw.Start();
        }
    }

    private static Task ExecuteMtpBackupAsync(
        DetectedDeviceItem device,
        BackupJobItem job,
        string destRoot,
        string folderTemplate,
        string dateFormat,
        DispatcherQueue dispatcher,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource();
        var staThread = new Thread(() =>
        {
            dynamic? shell = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType is null)
                    throw new InvalidOperationException("Windows Shell MTP service unavailable.");

                shell = Activator.CreateInstance(shellType);
                dynamic computer = shell!.NameSpace(17);
                dynamic? targetDevice = null;

                foreach (dynamic item in computer.Items())
                {
                    if (string.Equals(item.Name as string, device.MtpDeviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        targetDevice = item;
                        break;
                    }
                }

                if (targetDevice is null)
                    throw new DirectoryNotFoundException($"{device.MtpDeviceName} disconnected.");

                var mtpFiles = new List<dynamic>();
                CollectMtpFiles(targetDevice.GetFolder, mtpFiles, ct);

                int total = mtpFiles.Count;
                if (total == 0)
                {
                    dispatcher.TryEnqueue(() =>
                    {
                        job.StatusText = "No media files found on device";
                        job.ProgressPercentage = 100;
                        job.State = BackupJobState.Completed;
                    });
                    tcs.SetResult();
                    return;
                }

                string relDir = folderTemplate
                    .Replace("{date}", DateTime.Now.ToString(dateFormat), StringComparison.OrdinalIgnoreCase)
                    .Replace("{camera}", SanitizePathSegment(device.GearLabel), StringComparison.OrdinalIgnoreCase)
                    .Replace("{card_name}", "InternalStorage", StringComparison.OrdinalIgnoreCase)
                    .Replace("{media_type}", "Media", StringComparison.OrdinalIgnoreCase);

                string outDir = Path.Combine(destRoot, relDir);
                Directory.CreateDirectory(outDir);
                job.RecordCreatedDirectory(outDir);
                dynamic destFolder = shell.NameSpace(outDir);

                var sw = Stopwatch.StartNew();
                int done = 0;
                foreach (dynamic f in mtpFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    if (job.IsPaused)
                    {
                        sw.Stop();
                        job.WaitIfPausedAsync(ct).GetAwaiter().GetResult();
                        sw.Start();
                    }

                    string fName = f.Name as string ?? $"file_{done}";
                    job.RecordCopiedFile(Path.Combine(outDir, fName));

                    string eta = done > 0 && sw.Elapsed.TotalSeconds > 0.3
                        ? SpeedEstimator.FormatEta(((total - done) * sw.Elapsed.TotalSeconds) / done)
                        : "Estimating...";

                    dispatcher.TryEnqueue(() =>
                    {
                        job.StatusText = $"Copying {done + 1} of {total}...";
                        job.EstimatedTimeText = eta;
                        job.MetricsText = $"{done} / {total} files";
                        job.CurrentFileText = fName;
                        job.ProgressPercentage = (done * 100.0) / total;
                    });

                    destFolder.CopyHere(f, 16 | 4);
                    done++;
                }

                dispatcher.TryEnqueue(() =>
                {
                    job.StatusText = $"Completed • {done} files";
                    job.MetricsText = $"{done} / {total} files";
                    job.CurrentFileText = $"Saved to {outDir}";
                    job.ProgressPercentage = 100;
                    job.State = BackupJobState.Completed;
                });
                tcs.SetResult();
            }
            catch (OperationCanceledException)
            {
                dispatcher.TryEnqueue(() =>
                {
                    job.StatusText = "Cancelled";
                    job.State = BackupJobState.Cancelled;
                });
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                dispatcher.TryEnqueue(() =>
                {
                    job.StatusText = $"MTP Transfer Error: {ex.Message}";
                    job.State = BackupJobState.Error;
                });
                tcs.SetResult();
            }
            finally
            {
                if (shell is not null)
                {
                    try { Marshal.FinalReleaseComObject(shell); } catch { }
                }
            }
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.IsBackground = true;
        staThread.Start();
        return tcs.Task;
    }

    private static void CollectMtpFiles(dynamic folder, List<dynamic> results, CancellationToken ct)
    {
        if (folder is null) return;
        foreach (dynamic item in folder.Items())
        {
            ct.ThrowIfCancellationRequested();
            if (item.IsFolder)
            {
                CollectMtpFiles(item.GetFolder, results, ct);
            }
            else
            {
                string name = item.Name as string ?? string.Empty;
                string ext = Path.GetExtension(name);
                if (PhotoExtensions.Contains(ext) || VideoAudioExtensions.Contains(ext))
                {
                    results.Add(item);
                }
            }
        }
    }

    private static List<FileInfo> EnumerateMediaFiles(string root, BackupMode mode)
    {
        var list = new List<FileInfo>();
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.Hidden
        };

        foreach (var path in Directory.EnumerateFiles(root, "*.*", opts))
        {
            string ext = Path.GetExtension(path);
            bool include = mode switch
            {
                BackupMode.PhotosOnly => PhotoExtensions.Contains(ext),
                BackupMode.VideosOnly => VideoAudioExtensions.Contains(ext),
                BackupMode.FullContent => !string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase),
                _ => PhotoExtensions.Contains(ext) || VideoAudioExtensions.Contains(ext)
            };

            if (include)
            {
                list.Add(new FileInfo(path));
            }
        }

        return list;
    }

    private static async Task<bool> VerifySha256Async(string source, string dest, CancellationToken ct)
    {
        using var sha1 = SHA256.Create();
        using var sha2 = SHA256.Create();
        await using var s1 = File.OpenRead(source);
        await using var s2 = File.OpenRead(dest);
        byte[] h1 = await sha1.ComputeHashAsync(s1, ct);
        byte[] h2 = await sha2.ComputeHashAsync(s2, ct);
        return h1.SequenceEqual(h2);
    }

    private static void UpdateProgress(
        DispatcherQueue dispatcher,
        BackupJobItem job,
        SpeedEstimator estimator,
        int processedFiles,
        int totalFiles,
        long copiedBytes,
        long totalBytes,
        double elapsedSec,
        string statusText)
    {
        if (job.IsPaused)
            return;

        double pct = totalBytes > 0
            ? Math.Min(99.9, (copiedBytes * 100.0) / totalBytes)
            : (processedFiles * 100.0) / Math.Max(1, totalFiles);

        var (mbps, etaText) = estimator.Update(copiedBytes, totalBytes, elapsedSec);

        dispatcher.TryEnqueue(() =>
        {
            if (job.IsPaused || !job.IsActive)
                return;

            job.StatusText = statusText;
            job.EstimatedTimeText = etaText;
            job.MetricsText = $"{processedFiles} / {totalFiles} files • {mbps:F1} MB/s";
            job.ProgressPercentage = pct;
        });
    }

    private static string SanitizePathSegment(string input)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            input = input.Replace(c, '_');
        return string.IsNullOrWhiteSpace(input) ? "Unknown" : input.Trim();
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize, IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static bool TryEjectDrive(string rootPath)
    {
        try
        {
            string letter = rootPath.TrimEnd('\\');
            IntPtr handle = CreateFileW($@"\\.\{letter}", 0x80000000 | 0x40000000, 0x1 | 0x2, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle != new IntPtr(-1) && handle != IntPtr.Zero)
            {
                bool ok = DeviceIoControl(handle, 0x2D4808, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                CloseHandle(handle);
                return ok;
            }
        }
        catch { }
        return false;
    }
}
