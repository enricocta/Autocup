using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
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

public sealed class BackupHistoryFileRecord
{
    public string FileName { get; set; } = string.Empty;
    public string Status { get; set; } = "Copied";
}

public sealed class BackupHistoryRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string CardName { get; set; } = string.Empty;
    public string DestinationFolder { get; set; } = string.Empty;
    public DateTime CompletedAt { get; set; } = DateTime.Now;
    public string Status { get; set; } = "Completed";
    public List<BackupHistoryFileRecord> Files { get; set; } = [];
}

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
    public string PauseButtonGlyph => _state == BackupJobState.Paused ? "\uE768" : "\uE769";
    public string CancelButtonGlyph => "\uE711";

    public Visibility EtaVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ActiveControlsVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RemoveVisibility => IsActive ? Visibility.Collapsed : Visibility.Visible;

    public Brush ProgressBrush => ResolveWinUI3Brush(_state);

    public Brush PauseButtonForeground
    {
        get
        {
            if (_state == BackupJobState.Paused)
            {
                return ResolveBrushByKey("SystemFillColorSuccessBrush", Color.FromArgb(0xFF, 0x6C, 0xCB, 0x5F));
            }

            bool isLight = Application.Current?.RequestedTheme == ApplicationTheme.Light;
            return new SolidColorBrush(isLight
                ? Color.FromArgb(0xFF, 0x94, 0x72, 0x1E)
                : Color.FromArgb(0xFF, 0xD4, 0xB8, 0x6A));
        }
    }

    public Brush CancelButtonForeground =>
        ResolveBrushByKey("SystemFillColorCriticalBrush", Color.FromArgb(0xFF, 0xFF, 0x99, 0xA4));

    public void RefreshThemeBrushes()
    {
        OnPropertyChanged(nameof(ProgressBrush));
        OnPropertyChanged(nameof(PauseButtonForeground));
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
        OnPropertyChanged(nameof(PauseButtonGlyph));
        OnPropertyChanged(nameof(EtaVisibility));
        OnPropertyChanged(nameof(ActiveControlsVisibility));
        OnPropertyChanged(nameof(RemoveVisibility));
        OnPropertyChanged(nameof(ProgressBrush));
        OnPropertyChanged(nameof(PauseButtonForeground));
    }

    private static Brush ResolveWinUI3Brush(BackupJobState state) => state switch
    {
        BackupJobState.Paused => new SolidColorBrush(Application.Current?.RequestedTheme == ApplicationTheme.Light
            ? Color.FromArgb(0xFF, 0x94, 0x72, 0x1E)
            : Color.FromArgb(0xFF, 0xD4, 0xB8, 0x6A)),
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
    private static readonly SemaphoreSlim HistoryFileLock = new(1, 1);

    public static string HistoryStoreFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Autocup",
        "backup_history.json");

    public event Action? HistoryUpdated;

    private sealed class SpeedEstimator
    {
        private double _emaBytesPerSec;
        private long _lastWindowBytes;
        private double _lastWindowSec;

        public (double DisplayMbps, string EtaText) Update(long activeCopiedBytes, long remainingBytes, double elapsedSec)
        {
            if (elapsedSec < 0.35 || activeCopiedBytes < 256 * 1024)
            {
                return (0.0, "Estimating...");
            }

            double deltaSec = elapsedSec - _lastWindowSec;
            if (deltaSec >= 0.45)
            {
                long deltaBytes = activeCopiedBytes - _lastWindowBytes;
                double instantRate = deltaBytes / deltaSec;
                _emaBytesPerSec = _emaBytesPerSec <= 0
                    ? activeCopiedBytes / elapsedSec
                    : (0.30 * instantRate) + (0.70 * _emaBytesPerSec);

                _lastWindowBytes = activeCopiedBytes;
                _lastWindowSec = elapsedSec;
            }
            else if (_emaBytesPerSec <= 0)
            {
                _emaBytesPerSec = activeCopiedBytes / elapsedSec;
            }

            double displayMbps = _emaBytesPerSec / (1024.0 * 1024.0);
            if (_emaBytesPerSec <= 1024)
            {
                return (displayMbps, "Estimating...");
            }

            double etaSeconds = Math.Max(0, remainingBytes) / _emaBytesPerSec;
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

    public static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".heif", ".tif", ".tiff", ".webp",
        ".arw", ".cr2", ".cr3", ".nef", ".nrw", ".raf", ".dng", ".orf", ".rw2", ".pef", ".srw"
    };

    public static readonly HashSet<string> VideoAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mxf", ".avi", ".mkv", ".mts", ".m2ts", ".insv", ".lrv", ".360",
        ".wav", ".mp3", ".aac", ".flac", ".m4a"
    };

    public static readonly HashSet<string> SidecarExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xmp", ".xml", ".thm", ".lrf", ".srt", ".aae", ".ctg", ".bnp", ".inp", ".moi", ".pp3"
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
            StatusText = "Scanning files...",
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

    public static async Task<List<BackupHistoryRecord>> LoadPersistedHistoryAsync()
    {
        await HistoryFileLock.WaitAsync();
        try
        {
            if (!File.Exists(HistoryStoreFilePath))
                return [];

            string json = await File.ReadAllTextAsync(HistoryStoreFilePath);
            if (string.IsNullOrWhiteSpace(json))
                return [];

            return JsonSerializer.Deserialize<List<BackupHistoryRecord>>(json) ?? [];
        }
        catch
        {
            return [];
        }
        finally
        {
            HistoryFileLock.Release();
        }
    }

    private static async Task AppendPersistedHistoryAsync(BackupHistoryRecord record)
    {
        await HistoryFileLock.WaitAsync();
        try
        {
            string? dir = Path.GetDirectoryName(HistoryStoreFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            List<BackupHistoryRecord> existing = [];
            if (File.Exists(HistoryStoreFilePath))
            {
                try
                {
                    string raw = await File.ReadAllTextAsync(HistoryStoreFilePath);
                    if (!string.IsNullOrWhiteSpace(raw))
                        existing = JsonSerializer.Deserialize<List<BackupHistoryRecord>>(raw) ?? [];
                }
                catch { }
            }

            existing.Insert(0, record);
            if (existing.Count > 250)
            {
                existing = existing.Take(250).ToList();
            }

            string json = JsonSerializer.Serialize(existing, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(HistoryStoreFilePath, json);
        }
        catch { }
        finally
        {
            HistoryFileLock.Release();
        }
    }

    public static string NormalizeDateFormat(string? rawFormat)
    {
        if (string.IsNullOrWhiteSpace(rawFormat))
            return "yyyy-MM-dd";

        string normalized = rawFormat.Trim().Replace('.', '-');
        normalized = Regex.Replace(normalized, @"(?<![A-Za-z])mm(?![A-Za-z])", "MM");
        normalized = normalized.Replace("YYYY", "yyyy", StringComparison.Ordinal)
                               .Replace("YY", "yy", StringComparison.Ordinal);
        normalized = Regex.Replace(normalized, @"(?<![A-Za-z])DD(?![A-Za-z])", "dd");
        normalized = Regex.Replace(normalized, @"(?<![A-Za-z])D(?![A-Za-z])", "d");

        try
        {
            _ = DateTime.Now.ToString(normalized);
            return normalized;
        }
        catch
        {
            return "yyyy-MM-dd";
        }
    }

    public static string ClassifyMediaFolder(string extension)
    {
        if (PhotoExtensions.Contains(extension))
            return "Photos";
        if (SidecarExtensions.Contains(extension))
        {
            return extension.ToLowerInvariant() switch
            {
                ".xmp" or ".aae" or ".pp3" => "Photos",
                _ => "Videos"
            };
        }
        return "Videos";
    }

    public static string ClassifyMediaFolder(FileInfo file, bool copyPhotos = true, bool copyVideos = true)
    {
        string ext = file.Extension;
        if (PhotoExtensions.Contains(ext))
            return "Photos";
        if (VideoAudioExtensions.Contains(ext))
            return "Videos";

        return ResolveSidecarParentFolder(file, copyPhotos, copyVideos);
    }

    private static string ResolveSidecarParentFolder(FileInfo sidecarFile, bool copyPhotos, bool copyVideos)
    {
        string ext = sidecarFile.Extension.ToLowerInvariant();
        string stem = Path.GetFileNameWithoutExtension(sidecarFile.Name);
        string altStem = Regex.Replace(stem, @"M\d{2}$", string.Empty, RegexOptions.IgnoreCase);

        try
        {
            string? dir = sidecarFile.DirectoryName;
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                bool dirHasPhotos = false;
                bool dirHasVideos = false;

                foreach (var siblingPath in Directory.EnumerateFiles(dir))
                {
                    if (string.Equals(siblingPath, sidecarFile.FullName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string sibExt = Path.GetExtension(siblingPath);
                    bool isPhoto = PhotoExtensions.Contains(sibExt);
                    bool isVideo = VideoAudioExtensions.Contains(sibExt);
                    if (!isPhoto && !isVideo)
                        continue;

                    if (isPhoto) dirHasPhotos = true;
                    if (isVideo) dirHasVideos = true;

                    string sibStem = Path.GetFileNameWithoutExtension(siblingPath);
                    if (string.Equals(sibStem, stem, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(altStem) && string.Equals(sibStem, altStem, StringComparison.OrdinalIgnoreCase)))
                    {
                        return isPhoto ? "Photos" : "Videos";
                    }
                }

                if (ext is ".xmp" or ".aae" or ".pp3")
                    return "Photos";
                if (ext is ".xml" or ".thm" or ".lrf" or ".srt" or ".bnp" or ".inp" or ".moi")
                    return "Videos";

                if (dirHasVideos && !dirHasPhotos)
                    return "Videos";
                if (dirHasPhotos && !dirHasVideos)
                    return "Photos";
            }
        }
        catch { }

        if (ext is ".xmp" or ".aae" or ".pp3")
            return "Photos";
        if (ext is ".xml" or ".thm" or ".lrf" or ".srt" or ".bnp" or ".inp" or ".moi")
            return "Videos";

        return copyVideos && !copyPhotos ? "Videos" : "Photos";
    }

    private static DateTime ResolveCaptureDate(FileInfo file)
    {
        if (file.LastWriteTime.Year >= 2000 && file.LastWriteTime.Year <= 2035)
            return file.LastWriteTime;

        if (file.CreationTime.Year >= 2000 && file.CreationTime.Year <= 2035)
            return file.CreationTime;

        return DateTime.Now;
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
        string modeName = mode.ToString();
        bool copyPhotos = ReadRule(rules, modeName is not ("VideosOnly" or "SidecarsOnly"), "CopyPhotos");
        bool copyVideos = ReadRule(rules, modeName is not ("PhotosOnly" or "SidecarsOnly"), "CopyVideos");
        bool includeSidecars = ReadRule(rules, modeName is not ("PhotosOnly" or "VideosOnly"), "IncludeSidecars");
        bool fullCardContent = ReadRule(rules, modeName == "FullContent", "FullCardContent");

        var dupPolicy = ReadRule(rules, DuplicatePolicy.Skip, "DuplicatePolicy", "SelectedDuplicatePolicy");
        bool verifyChecksum = rules.VerifyChecksum;
        var ct = job.CancellationSource.Token;

        string cardLabel = string.IsNullOrWhiteSpace(device.VolumeLabel) ? device.DisplayName : device.VolumeLabel;

        try
        {
            if (device.IsMtp)
            {
                await ExecuteMtpBackupAsync(services, device, cardLabel, job, destRoot, folderTemplate, dateFormat, dispatcher, ct);
                return;
            }

            string sourceRoot = Path.GetFullPath(device.RootPath!);
            if (destRoot.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase) ||
                sourceRoot.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Destination folder cannot be inside the source device.");
            }

            var files = EnumerateMediaFiles(sourceRoot, copyPhotos, copyVideos, includeSidecars, fullCardContent);
            int totalFiles = files.Count;
            long totalBytes = files.Sum(f => f.Length);

            if (totalFiles == 0)
            {
                dispatcher.TryEnqueue(() =>
                {
                    job.StatusText = "No matching files found";
                    job.MetricsText = "0 / 0 files";
                    job.ProgressPercentage = 100;
                    job.State = BackupJobState.Completed;
                });
                return;
            }

            long processedBytes = 0;
            long activeCopiedBytes = 0;
            int processedFiles = 0;
            int copiedCount = 0;
            int skippedCount = 0;
            long lastUiTickMs = 0;
            string? resolvedCardFolder = null;
            var recordedItems = new List<(string FileName, string Status)>();
            var estimator = new SpeedEstimator();
            var sw = Stopwatch.StartNew();

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWithStopwatchAsync(job, sw, ct);

                string mediaFolder = ClassifyMediaFolder(file, copyPhotos, copyVideos);
                DateTime captureTime = ResolveCaptureDate(file);
                string dateStamp = captureTime.ToString(dateFormat);

                string relDir = folderTemplate
                    .Replace("{date}", SanitizePathSegment(dateStamp), StringComparison.OrdinalIgnoreCase)
                    .Replace("{camera}", SanitizePathSegment(device.GearLabel), StringComparison.OrdinalIgnoreCase)
                    .Replace("{card_name}", SanitizePathSegment(cardLabel), StringComparison.OrdinalIgnoreCase)
                    .Replace("{media_type}", mediaFolder, StringComparison.OrdinalIgnoreCase);

                string targetDir = Path.Combine(destRoot, relDir);
                Directory.CreateDirectory(targetDir);
                job.RecordCreatedDirectory(targetDir);
                resolvedCardFolder ??= ResolveCardFolderFromTargetDir(targetDir, cardLabel);
                string targetPath = Path.Combine(targetDir, file.Name);

                if (File.Exists(targetPath))
                {
                    var existingInfo = new FileInfo(targetPath);
                    bool exactSizeMatch = existingInfo.Length == file.Length;
                    bool timestampMatch = Math.Abs((existingInfo.LastWriteTimeUtc - file.LastWriteTimeUtc).TotalSeconds) <= 2.0;

                    bool alreadyBackedUp = false;
                    if (dupPolicy == DuplicatePolicy.Skip && exactSizeMatch)
                    {
                        if (timestampMatch)
                        {
                            alreadyBackedUp = true;
                        }
                        else if (verifyChecksum)
                        {
                            dispatcher.TryEnqueue(() => job.StatusText = $"Checking existing {file.Name}...");
                            alreadyBackedUp = await VerifySha256Async(file.FullName, targetPath, ct);
                        }
                    }

                    if (alreadyBackedUp)
                    {
                        processedFiles++;
                        skippedCount++;
                        processedBytes += file.Length;
                        recordedItems.Add((file.Name, "SkippedDuplicate"));
                        UpdateProgressThrottled(
                            dispatcher,
                            job,
                            estimator,
                            processedFiles,
                            totalFiles,
                            processedBytes,
                            activeCopiedBytes,
                            totalBytes,
                            sw.Elapsed.TotalSeconds,
                            $"Skipped {file.Name} (already backed up)",
                            ref lastUiTickMs,
                            force: processedFiles == totalFiles);
                        continue;
                    }

                    string baseName = Path.GetFileNameWithoutExtension(file.Name);
                    int counter = 1;
                    while (File.Exists(targetPath))
                    {
                        targetPath = Path.Combine(targetDir, $"{baseName}_{counter}{file.Extension}");
                        counter++;
                    }
                }

                UpdateProgressThrottled(
                    dispatcher,
                    job,
                    estimator,
                    processedFiles,
                    totalFiles,
                    processedBytes,
                    activeCopiedBytes,
                    totalBytes,
                    sw.Elapsed.TotalSeconds,
                    $"Copying {file.Name}",
                    ref lastUiTickMs,
                    force: true);

                await CopyFileAtomicallyAsync(
                    file,
                    targetPath,
                    verifyChecksum,
                    job,
                    sw,
                    ct,
                    delta =>
                    {
                        processedBytes += delta;
                        activeCopiedBytes += delta;
                        UpdateProgressThrottled(
                            dispatcher,
                            job,
                            estimator,
                            processedFiles,
                            totalFiles,
                            processedBytes,
                            activeCopiedBytes,
                            totalBytes,
                            sw.Elapsed.TotalSeconds,
                            $"Copying {file.Name}",
                            ref lastUiTickMs,
                            force: false);
                    },
                    () => dispatcher.TryEnqueue(() => job.StatusText = $"Verifying {file.Name}..."));

                job.RecordCopiedFile(targetPath);
                recordedItems.Add((Path.GetFileName(targetPath), "Copied"));
                processedFiles++;
                copiedCount++;
                UpdateProgressThrottled(
                    dispatcher,
                    job,
                    estimator,
                    processedFiles,
                    totalFiles,
                    processedBytes,
                    activeCopiedBytes,
                    totalBytes,
                    sw.Elapsed.TotalSeconds,
                    file.Name,
                    ref lastUiTickMs,
                    force: processedFiles == totalFiles);
            }

            double finalMbps = sw.Elapsed.TotalSeconds > 0.1 && activeCopiedBytes > 0
                ? (activeCopiedBytes / (1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds
                : 0;

            string doneSummary;
            string doneMetrics;
            if (copiedCount == 0 && skippedCount > 0)
            {
                doneSummary = $"Up to date • {skippedCount} existing files skipped";
                doneMetrics = $"{totalFiles} / {totalFiles} files • Instant skip";
            }
            else if (skippedCount > 0)
            {
                doneSummary = $"Completed • {copiedCount} copied, {skippedCount} skipped";
                doneMetrics = $"{totalFiles} / {totalFiles} files • {finalMbps:F1} MB/s";
            }
            else
            {
                doneSummary = $"Completed • {copiedCount} files";
                doneMetrics = $"{totalFiles} / {totalFiles} files • {finalMbps:F1} MB/s";
            }

            string finalFolder = resolvedCardFolder ?? destRoot;
            var historyRecord = new BackupHistoryRecord
            {
                CardName = cardLabel,
                DestinationFolder = finalFolder,
                CompletedAt = DateTime.Now,
                Status = "Completed",
                Files = recordedItems.Select(x => new BackupHistoryFileRecord
                {
                    FileName = x.FileName,
                    Status = x.Status
                }).ToList()
            };

            await AppendPersistedHistoryAsync(historyRecord);
            await TrySaveHistorySessionAsync(services, cardLabel, finalFolder, historyRecord.CompletedAt, "Completed", recordedItems);

            dispatcher.TryEnqueue(() =>
            {
                job.StatusText = doneSummary;
                job.MetricsText = doneMetrics;
                job.CurrentFileText = $"Saved to {finalFolder}";
                job.ProgressPercentage = 100;
                job.State = BackupJobState.Completed;

                HistoryUpdated?.Invoke();
                try
                {
                    var historyVm = services.GetService<HistoryViewModel>();
                    historyVm?.SearchCommand.Execute(null);
                }
                catch { }
            });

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

    private static string ResolveCardFolderFromTargetDir(string targetDir, string cardLabel)
    {
        var dir = new DirectoryInfo(targetDir);
        string sanitizedCard = SanitizePathSegment(cardLabel);
        var current = dir;
        while (current is not null)
        {
            if (string.Equals(current.Name, sanitizedCard, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(current.Name, cardLabel, StringComparison.OrdinalIgnoreCase))
            {
                return current.FullName;
            }
            current = current.Parent;
        }

        if (dir.Name is "Photos" or "Videos" or "Sidecar" or "Media" && dir.Parent is not null)
            return dir.Parent.FullName;

        return dir.FullName;
    }

    private static async Task TrySaveHistorySessionAsync(
        IServiceProvider services,
        string cardName,
        string destinationFolder,
        DateTime completedAt,
        string statusText,
        List<(string FileName, string Status)> items)
    {
        try
        {
            var historyServiceType = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a => { try { return a.GetTypes(); } catch { return []; } })
                .FirstOrDefault(t => t.Name == "HistoryService");

            if (historyServiceType is null)
                return;

            var historyService = services.GetService(historyServiceType);
            if (historyService is null)
                return;

            var sessionType = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a => { try { return a.GetTypes(); } catch { return []; } })
                .FirstOrDefault(t => t.Name == "BackupSession");

            if (sessionType is null || sessionType.GetConstructor(Type.EmptyTypes) is null)
                return;

            var session = Activator.CreateInstance(sessionType);
            if (session is null)
                return;

            SetAnyProperty(session, cardName, "CardName", "DeviceName", "VolumeLabel", "Title");
            SetAnyProperty(session, destinationFolder, "DestinationPath", "DestinationFolder", "FolderPath", "OutputPath");
            SetAnyProperty(session, completedAt, "CompletedAt", "EndTime", "FinishedAt", "Timestamp", "CreatedAt", "StartedAt");

            var statusProp = sessionType.GetProperty("Status");
            if (statusProp is not null && statusProp.CanWrite)
            {
                if (statusProp.PropertyType == typeof(string))
                    statusProp.SetValue(session, statusText);
                else if (statusProp.PropertyType.IsEnum && Enum.TryParse(statusProp.PropertyType, statusText, true, out var parsedStatus))
                    statusProp.SetValue(session, parsedStatus);
            }

            var filesProp = sessionType.GetProperty("Files") ?? sessionType.GetProperty("Items") ?? sessionType.GetProperty("Entries");
            if (filesProp?.GetValue(session) is System.Collections.IList fileList)
            {
                var elemType = filesProp.PropertyType.IsGenericType
                    ? filesProp.PropertyType.GetGenericArguments()[0]
                    : null;

                if (elemType is not null && elemType.GetConstructor(Type.EmptyTypes) is not null)
                {
                    foreach (var (fileName, itemStatus) in items)
                    {
                        var itemObj = Activator.CreateInstance(elemType);
                        if (itemObj is null) continue;
                        SetAnyProperty(itemObj, fileName, "FileName", "Name", "RelativePath");
                        var itemStatusProp = elemType.GetProperty("Status") ?? elemType.GetProperty("Outcome") ?? elemType.GetProperty("Result");
                        if (itemStatusProp is not null && itemStatusProp.CanWrite)
                        {
                            if (itemStatusProp.PropertyType == typeof(string))
                                itemStatusProp.SetValue(itemObj, itemStatus);
                            else if (itemStatusProp.PropertyType.IsEnum && Enum.TryParse(itemStatusProp.PropertyType, itemStatus, true, out var parsedItemStatus))
                                itemStatusProp.SetValue(itemObj, parsedItemStatus);
                        }
                        fileList.Add(itemObj);
                    }
                }
            }

            var saveMethod = historyServiceType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => (m.Name.Contains("Add", StringComparison.OrdinalIgnoreCase) ||
                                      m.Name.Contains("Save", StringComparison.OrdinalIgnoreCase) ||
                                      m.Name.Contains("Record", StringComparison.OrdinalIgnoreCase)) &&
                                     m.GetParameters().Length == 1 &&
                                     m.GetParameters()[0].ParameterType.IsAssignableFrom(sessionType));

            if (saveMethod is not null)
            {
                var result = saveMethod.Invoke(historyService, [session]);
                if (result is Task task)
                    await task;
            }
        }
        catch { }
    }

    private static void SetAnyProperty(object target, object value, params string[] names)
    {
        var type = target.GetType();
        foreach (var name in names)
        {
            var prop = type.GetProperty(name);
            if (prop is not null && prop.CanWrite && prop.PropertyType.IsInstanceOfType(value))
            {
                prop.SetValue(target, value);
                return;
            }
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

            var tempInfo = new FileInfo(tempPath);
            if (!tempInfo.Exists || tempInfo.Length != sourceFile.Length)
            {
                throw new IOException($"Incomplete copy detected for {sourceFile.Name} ({tempInfo.Length} / {sourceFile.Length} bytes).");
            }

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

            File.Move(tempPath, finalDestPath, overwrite: false);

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

    private Task ExecuteMtpBackupAsync(
        IServiceProvider services,
        DetectedDeviceItem device,
        string cardLabel,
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

                string sanitizedCard = SanitizePathSegment(cardLabel);
                string relDir = folderTemplate
                    .Replace("{date}", DateTime.Now.ToString(dateFormat), StringComparison.OrdinalIgnoreCase)
                    .Replace("{camera}", SanitizePathSegment(device.GearLabel), StringComparison.OrdinalIgnoreCase)
                    .Replace("{card_name}", sanitizedCard, StringComparison.OrdinalIgnoreCase)
                    .Replace("{media_type}", "Media", StringComparison.OrdinalIgnoreCase);

                string outDir = Path.Combine(destRoot, relDir);
                Directory.CreateDirectory(outDir);
                job.RecordCreatedDirectory(outDir);
                string cardFolder = ResolveCardFolderFromTargetDir(outDir, cardLabel);
                dynamic destFolder = shell.NameSpace(outDir);

                var recordedItems = new List<(string FileName, string Status)>();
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
                    recordedItems.Add((fName, "Copied"));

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

                var historyRecord = new BackupHistoryRecord
                {
                    CardName = cardLabel,
                    DestinationFolder = cardFolder,
                    CompletedAt = DateTime.Now,
                    Status = "Completed",
                    Files = recordedItems.Select(x => new BackupHistoryFileRecord
                    {
                        FileName = x.FileName,
                        Status = x.Status
                    }).ToList()
                };

                AppendPersistedHistoryAsync(historyRecord).GetAwaiter().GetResult();
                TrySaveHistorySessionAsync(services, cardLabel, cardFolder, historyRecord.CompletedAt, "Completed", recordedItems).GetAwaiter().GetResult();

                dispatcher.TryEnqueue(() =>
                {
                    job.StatusText = $"Completed • {done} files";
                    job.MetricsText = $"{done} / {total} files";
                    job.CurrentFileText = $"Saved to {cardFolder}";
                    job.ProgressPercentage = 100;
                    job.State = BackupJobState.Completed;
                    HistoryUpdated?.Invoke();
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
                if (PhotoExtensions.Contains(ext) || VideoAudioExtensions.Contains(ext) || SidecarExtensions.Contains(ext))
                {
                    results.Add(item);
                }
            }
        }
    }

    private static List<FileInfo> EnumerateMediaFiles(string root, bool copyPhotos, bool copyVideos, bool includeSidecars, bool fullCardContent)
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
            bool include = fullCardContent
                ? !string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase)
                : (copyPhotos && PhotoExtensions.Contains(ext)) ||
                  (copyVideos && VideoAudioExtensions.Contains(ext)) ||
                  (includeSidecars && SidecarExtensions.Contains(ext));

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

    private static void UpdateProgressThrottled(
        DispatcherQueue dispatcher,
        BackupJobItem job,
        SpeedEstimator estimator,
        int processedFiles,
        int totalFiles,
        long processedBytes,
        long activeCopiedBytes,
        long totalBytes,
        double elapsedSec,
        string statusText,
        ref long lastUiTickMs,
        bool force)
    {
        if (job.IsPaused)
            return;

        long nowMs = Environment.TickCount64;
        if (!force && (nowMs - lastUiTickMs) < 60)
            return;
        lastUiTickMs = nowMs;

        double pct = totalBytes > 0
            ? Math.Min(99.9, (processedBytes * 100.0) / totalBytes)
            : (processedFiles * 100.0) / Math.Max(1, totalFiles);

        long remainingBytes = Math.Max(0, totalBytes - processedBytes);
        var (mbps, etaText) = estimator.Update(activeCopiedBytes, remainingBytes, elapsedSec);
        string metrics = activeCopiedBytes > 0
            ? $"{processedFiles} / {totalFiles} files • {mbps:F1} MB/s"
            : $"{processedFiles} / {totalFiles} files • Checking...";

        dispatcher.TryEnqueue(() =>
        {
            if (job.IsPaused || !job.IsActive)
                return;

            job.StatusText = statusText;
            job.EstimatedTimeText = etaText;
            job.MetricsText = metrics;
            job.ProgressPercentage = pct;
        });
    }

    private static string SanitizePathSegment(string input)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            input = input.Replace(c, '_');
        return string.IsNullOrWhiteSpace(input) ? "Unknown" : input.Trim();
    }

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
    private const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;
    private const uint FSCTL_LOCK_VOLUME = 0x00090018;
    private const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint DN_REMOVABLE = 0x00004000;
    private const uint CR_SUCCESS = 0;

    private static readonly Guid GUID_DEVINTERFACE_DISK = new("53F56307-B6BF-11D0-94F2-00A0C91EFB8B");

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_DEVICE_NUMBER
    {
        public uint DeviceType;
        public uint DeviceNumber;
        public uint PartitionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize, ref STORAGE_DEVICE_NUMBER lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize, IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Request_Device_EjectW(uint dnDevInst, out int pVetoType, string? pszVetoName, uint ulNameLength, uint ulFlags);

    public static bool TryEjectDrive(string rootPath)
    {
        try
        {
            string letter = rootPath.TrimEnd('\\');
            string driveRoot = $"{letter}\\";

            if (TryEjectViaShellVerb(driveRoot))
                return true;

            if (TryEjectViaWindowsPnP(letter))
                return true;

            return TryEjectVolumeFallback(letter);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryEjectViaShellVerb(string driveRoot)
    {
        bool verbInvoked = false;
        var staThread = new Thread(() =>
        {
            dynamic? shell = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType is null)
                    return;

                shell = Activator.CreateInstance(shellType);
                if (shell is null)
                    return;

                dynamic? computer = shell.NameSpace(17);
                dynamic? driveItem = computer?.ParseName(driveRoot);
                if (driveItem is null)
                    return;

                driveItem.InvokeVerb("Eject");
                verbInvoked = true;
            }
            catch { }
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
        staThread.Join(3000);

        if (!verbInvoked)
            return false;

        for (int i = 0; i < 10; i++)
        {
            Thread.Sleep(250);
            try
            {
                if (!new DriveInfo(driveRoot).IsReady)
                    return true;
            }
            catch
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetStorageDeviceNumber(string devicePath, out STORAGE_DEVICE_NUMBER devNum)
    {
        devNum = default;
        IntPtr handle = CreateFileW(devicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1) || handle == IntPtr.Zero)
            return false;

        try
        {
            return DeviceIoControl(
                handle,
                IOCTL_STORAGE_GET_DEVICE_NUMBER,
                IntPtr.Zero,
                0,
                ref devNum,
                (uint)Marshal.SizeOf<STORAGE_DEVICE_NUMBER>(),
                out _,
                IntPtr.Zero);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool TryEjectViaWindowsPnP(string volumeLetter)
    {
        if (!TryGetStorageDeviceNumber($@"\\.\{volumeLetter}", out var targetNum))
            return false;

        Guid diskGuid = GUID_DEVINTERFACE_DISK;
        IntPtr hDevInfo = SetupDiGetClassDevsW(ref diskGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (hDevInfo == new IntPtr(-1) || hDevInfo == IntPtr.Zero)
            return false;

        try
        {
            uint index = 0;
            var ifaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            while (SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref diskGuid, index, ref ifaceData))
            {
                index++;
                var devInfoData = new SP_DEVINFO_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>()
                };

                SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, IntPtr.Zero, 0, out uint reqSize, ref devInfoData);
                if (reqSize == 0)
                    continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, detailBuf, reqSize, out _, ref devInfoData))
                        continue;

                    string? diskPath = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                    if (string.IsNullOrEmpty(diskPath))
                        continue;

                    if (!TryGetStorageDeviceNumber(diskPath, out var diskNum))
                        continue;

                    if (diskNum.DeviceType == targetNum.DeviceType && diskNum.DeviceNumber == targetNum.DeviceNumber)
                    {
                        uint ejectTarget = ResolveHighestRemovableDevInst(devInfoData.DevInst);
                        uint cr = CM_Request_Device_EjectW(ejectTarget, out _, null, 0, 0);
                        return cr == CR_SUCCESS;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(hDevInfo);
        }

        return false;
    }

    private static uint ResolveHighestRemovableDevInst(uint diskDevInst)
    {
        uint current = diskDevInst;
        uint bestRemovable = diskDevInst;

        for (int depth = 0; depth < 6; depth++)
        {
            if (CM_Get_DevNode_Status(out uint status, out _, current, 0) == CR_SUCCESS &&
                (status & DN_REMOVABLE) != 0)
            {
                bestRemovable = current;
            }

            if (CM_Get_Parent(out uint parent, current, 0) != CR_SUCCESS || parent == 0 || parent == current)
                break;

            current = parent;
        }

        return bestRemovable;
    }

    private static bool TryEjectVolumeFallback(string volumeLetter)
    {
        IntPtr handle = CreateFileW($@"\\.\{volumeLetter}", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1) || handle == IntPtr.Zero)
            return false;

        try
        {
            DeviceIoControl(handle, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            DeviceIoControl(handle, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            return DeviceIoControl(handle, IOCTL_STORAGE_EJECT_MEDIA, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}

