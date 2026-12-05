using System.Diagnostics;
using System.Security.Cryptography;
using Autocup.Core.Abstractions;
using Autocup.Core.Models;

namespace Autocup.Core.Services;

public sealed class IngestionOrchestrator(
    PathTemplateEngine pathEngine,
    IHistoryRepository repository,
    ISafeVolumeService volumeService)
{
    private const string TempSuffix = ".autocup.tmp";

    public async Task<BackupSessionRecord> ExecuteBackupAsync(
        RemovableDriveInfo drive,
        IngestionRuleSet globalRules,
        IProgress<TransferProgressUpdate>? progress,
        CancellationToken externalCt)
    {
        var sessionStart = DateTimeOffset.UtcNow;
        var profile = await repository.GetCardProfileAsync(drive.UniqueCardId, externalCt);

        var effectiveCardName = profile?.DisplayName ?? (string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "MemoryCard" : drive.VolumeLabel);
        var destRoot = profile?.CustomDestinationRoot ?? globalRules.DefaultDestinationRoot;
        var dateFormat = profile?.CustomDateFormat ?? globalRules.DateFormat;
        var folderTemplate = profile?.CustomFolderTemplate ?? globalRules.FolderTemplate;
        var mode = profile?.OverrideBackupMode ?? globalRules.Mode;
        var duplicatePolicy = profile?.OverrideDuplicatePolicy ?? globalRules.DuplicateAction;

        var sessionIndex = await repository.GetDailySessionIndexAsync(
            drive.UniqueCardId,
            DateOnly.FromDateTime(sessionStart.LocalDateTime),
            externalCt);

        var sessionRootPreview = pathEngine.ResolveTargetDirectory(
            destRoot, folderTemplate, dateFormat, sessionStart,
            effectiveCardName, drive.UniqueCardId, MediaCategory.Photo, ".tmp", sessionIndex, cameraType: drive.CameraType);

        var session = new BackupSessionRecord
        {
            StartedAt = sessionStart,
            CardName = effectiveCardName,
            CardIdentifier = drive.UniqueCardId,
            SourceDrive = drive.DriveLetter,
            DestinationPath = sessionRootPreview,
            BackupMode = mode,
            DuplicatePolicy = duplicatePolicy
        };

        await repository.CreateSessionAsync(session, externalCt);

        string? activeTempFile = null;

        try
        {
            var candidates = EnumerateMediaFiles(drive.DriveLetter, globalRules, mode).ToList();
            session.TotalFiles = candidates.Count;
            session.TotalBytes = candidates.Sum(c => c.Length);
            await repository.UpdateSessionAsync(session, externalCt);

            EnsureDestinationCapacity(destRoot, session.TotalBytes + (64L * 1024 * 1024), globalRules.AutoCreateFolders);

            var stopwatch = Stopwatch.StartNew();
            long bytesTransferred = 0;
            int processedCount = 0;

            foreach (var sourceFile in candidates)
            {
                externalCt.ThrowIfCancellationRequested();

                var relativePath = Path.GetRelativePath(drive.DriveLetter, sourceFile.FullName);
                var category = ClassifyFile(sourceFile.Extension, globalRules);

                var targetDir = pathEngine.ResolveTargetDirectory(
                    destRoot,
                    folderTemplate,
                    dateFormat,
                    sessionStart,
                    effectiveCardName,
                    drive.UniqueCardId,
                    category,
                    sourceFile.Extension,
                    sessionIndex,
                    existingFolderOwnerLookup: folder =>
                        repository.GetFolderCardOwnerAsync(folder, externalCt).GetAwaiter().GetResult(), cameraType: drive.CameraType);

                if (globalRules.AutoCreateFolders)
                {
                    Directory.CreateDirectory(targetDir);
                }
                else if (!Directory.Exists(targetDir))
                {
                    throw new DirectoryNotFoundException(
                        $"Target directory '{targetDir}' does not exist and Auto-Create Folders is disabled.");
                }

                var intendedDestPath = Path.Combine(targetDir, sourceFile.Name);
                var isDuplicate = await CheckIsDuplicateAsync(
                    sourceFile, relativePath, intendedDestPath, drive.UniqueCardId, globalRules, externalCt);

                if (isDuplicate && duplicatePolicy == DuplicatePolicy.Skip)
                {
                    session.SkippedFiles++;
                    processedCount++;

                    await repository.AppendFileRecordAsync(new FileTransferRecord
                    {
                        SessionId = session.SessionId,
                        FileName = sourceFile.Name,
                        SourceRelativePath = relativePath,
                        DestinationFullPath = intendedDestPath,
                        MediaCategory = category,
                        FileSize = sourceFile.Length,
                        Outcome = FileTransferOutcome.SkippedDuplicate
                    }, externalCt);

                    ReportProgress(progress, session, sourceFile.Name, processedCount, bytesTransferred, stopwatch, "Skipped duplicate");
                    continue;
                }

                var finalDestPath = isDuplicate && duplicatePolicy == DuplicatePolicy.Rename
                    ? pathEngine.ResolveDuplicateFileName(targetDir, sourceFile.Name, globalRules.DuplicateRenamePattern)
                    : intendedDestPath;

                activeTempFile = finalDestPath + TempSuffix;

                try
                {
                    var verifiedHash = await CopyAndVerifyAtomicAsync(
                        sourceFile.FullName,
                        activeTempFile,
                        finalDestPath,
                        globalRules.VerifyChecksum,
                        chunkBytes =>
                        {
                            bytesTransferred += chunkBytes;
                            ReportProgress(progress, session, sourceFile.Name, processedCount, bytesTransferred, stopwatch, "Copying & verifying");
                        },
                        externalCt);

                    activeTempFile = null;
                    processedCount++;

                    if (isDuplicate)
                        session.RenamedFiles++;
                    else
                        session.CopiedFiles++;

                    await repository.AppendFileRecordAsync(new FileTransferRecord
                    {
                        SessionId = session.SessionId,
                        FileName = Path.GetFileName(finalDestPath),
                        SourceRelativePath = relativePath,
                        DestinationFullPath = finalDestPath,
                        MediaCategory = category,
                        FileSize = sourceFile.Length,
                        Checksum = verifiedHash,
                        Outcome = isDuplicate ? FileTransferOutcome.RenamedDuplicate : FileTransferOutcome.Copied
                    }, externalCt);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    CleanupTempFile(activeTempFile);
                    activeTempFile = null;

                    if (!Directory.Exists(drive.DriveLetter))
                        throw new OperationCanceledException("Memory card was disconnected mid-transfer.", ex, externalCt);

                    session.FailedFiles++;
                    processedCount++;

                    await repository.AppendFileRecordAsync(new FileTransferRecord
                    {
                        SessionId = session.SessionId,
                        FileName = sourceFile.Name,
                        SourceRelativePath = relativePath,
                        DestinationFullPath = finalDestPath,
                        MediaCategory = category,
                        FileSize = sourceFile.Length,
                        Outcome = FileTransferOutcome.Failed,
                        ErrorMessage = ex.Message
                    }, externalCt);
                }
            }

            session.Status = session.FailedFiles > 0
                ? SessionStatus.CompletedWithWarnings
                : SessionStatus.Completed;

            if (globalRules.AutoFormatCard &&
                profile?.AllowAutoFormat == true &&
                globalRules.VerifyChecksum &&
                session.FailedFiles == 0 &&
                session.Status == SessionStatus.Completed)
            {
                ReportProgress(progress, session, string.Empty, processedCount, bytesTransferred, stopwatch, "Formatting card...");
                var (formatted, formatMsg) = await volumeService.FormatRemovableVolumeAsync(
                    drive.DriveLetter, drive.VolumeLabel, externalCt);

                session.FormattedCard = formatted;
                if (!formatted)
                {
                    session.Status = SessionStatus.CompletedWithWarnings;
                    session.NotesOrError = $"Backup succeeded, but format skipped/failed: {formatMsg}";
                }
            }

            if (globalRules.AutoEjectCard)
            {
                ReportProgress(progress, session, string.Empty, processedCount, bytesTransferred, stopwatch, "Ejecting card safely...");
                var (ejected, ejectMsg) = await volumeService.EjectRemovableVolumeAsync(drive.DriveLetter, externalCt);
                session.EjectedCard = ejected;
                if (!ejected)
                {
                    session.Status = SessionStatus.CompletedWithWarnings;
                    session.NotesOrError = AppendNote(session.NotesOrError, $"Safe eject warning: {ejectMsg}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            CleanupTempFile(activeTempFile);
            session.Status = Directory.Exists(drive.DriveLetter)
                ? SessionStatus.Cancelled
                : SessionStatus.Interrupted;
            session.NotesOrError = session.Status == SessionStatus.Interrupted
                ? "Premature ejection detected. Partial destination file quarantined and removed."
                : "Backup cancelled by user.";
        }
        catch (Exception ex)
        {
            CleanupTempFile(activeTempFile);
            session.Status = SessionStatus.Failed;
            session.NotesOrError = ex.Message;
        }
        finally
        {
            session.CompletedAt = DateTimeOffset.UtcNow;
            await repository.UpdateSessionAsync(session, CancellationToken.None);
        }

        return session;
    }

    private static async Task<string?> CopyAndVerifyAtomicAsync(
        string sourcePath,
        string tempDestPath,
        string finalDestPath,
        bool verifyChecksum,
        Action<int> onBytesWritten,
        CancellationToken ct)
    {
        const int bufferSize = 1024 * 1024;
        using var sourceHash = verifyChecksum ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

        await using (var srcStream = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var dstStream = new FileStream(
            tempDestPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            var buffer = new byte[bufferSize];
            int bytesRead;
            while ((bytesRead = await srcStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                sourceHash?.AppendData(buffer, 0, bytesRead);
                await dstStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                onBytesWritten(bytesRead);
            }

            await dstStream.FlushAsync(ct);
        }

        string? sourceHex = null;
        if (verifyChecksum && sourceHash is not null)
        {
            sourceHex = Convert.ToHexString(sourceHash.GetHashAndReset());

            await using var verifyStream = new FileStream(
                tempDestPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var destHashBytes = await SHA256.HashDataAsync(verifyStream, ct);
            var destHex = Convert.ToHexString(destHashBytes);

            if (!string.Equals(sourceHex, destHex, StringComparison.OrdinalIgnoreCase))
            {
                CleanupTempFile(tempDestPath);
                throw new IOException($"SHA-256 verification mismatch on '{Path.GetFileName(finalDestPath)}'.");
            }
        }

        var srcLastWrite = File.GetLastWriteTimeUtc(sourcePath);
        File.SetLastWriteTimeUtc(tempDestPath, srcLastWrite);
        File.Move(tempDestPath, finalDestPath, overwrite: false);

        return sourceHex;
    }

    private async Task<bool> CheckIsDuplicateAsync(
        FileInfo sourceFile,
        string relativePath,
        string intendedDestPath,
        string uniqueCardId,
        IngestionRuleSet rules,
        CancellationToken ct)
    {
        if (File.Exists(intendedDestPath))
        {
            var existingInfo = new FileInfo(intendedDestPath);
            if (existingInfo.Length == sourceFile.Length)
            {
                if (!rules.UseChecksumForDuplicateMatch)
                    return true;

                var srcHash = await ComputeFileHashAsync(sourceFile.FullName, ct);
                var dstHash = await ComputeFileHashAsync(intendedDestPath, ct);
                return string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase);
            }
        }

        string? candidateHash = rules.UseChecksumForDuplicateMatch
            ? await ComputeFileHashAsync(sourceFile.FullName, ct)
            : null;

        return await repository.WasFilePreviouslyBackedUpAsync(
            uniqueCardId, relativePath, sourceFile.Length, candidateHash, ct);
    }

    private static async Task<string> ComputeFileHashAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash);
    }

    private static IEnumerable<FileInfo> EnumerateMediaFiles(string rootPath, IngestionRuleSet rules, BackupMode mode)
    {
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(rootPath));

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (rules.IgnoredFolderNames.Contains(current.Name))
                continue;

            DirectoryInfo[] subDirs;
            try { subDirs = current.GetDirectories(); }
            catch { continue; }

            foreach (var dir in subDirs)
                stack.Push(dir);

            FileInfo[] files;
            try { files = current.GetFiles(); }
            catch { continue; }

            foreach (var file in files)
            {
                if ((file.Attributes & FileAttributes.System) != 0)
                    continue;

                if (IsIncludedByMode(file.Extension, rules, mode))
                    yield return file;
            }
        }
    }

    private static bool IsIncludedByMode(string ext, IngestionRuleSet rules, BackupMode mode) => mode switch
    {
        BackupMode.FullContent => true,
        BackupMode.PhotosOnly => rules.PhotoExtensions.Contains(ext) ||
                                 (rules.IncludeSidecars && rules.SidecarExtensions.Contains(ext)),
        BackupMode.VideosOnly => rules.VideoExtensions.Contains(ext) ||
                                 (rules.IncludeSidecars && rules.SidecarExtensions.Contains(ext)),
        BackupMode.PhotosAndVideos => rules.PhotoExtensions.Contains(ext) ||
                                      rules.VideoExtensions.Contains(ext) ||
                                      (rules.IncludeSidecars && rules.SidecarExtensions.Contains(ext)),
        _ => false
    };

    private static MediaCategory ClassifyFile(string ext, IngestionRuleSet rules)
    {
        if (rules.PhotoExtensions.Contains(ext)) return MediaCategory.Photo;
        if (rules.VideoExtensions.Contains(ext)) return MediaCategory.Video;
        if (rules.SidecarExtensions.Contains(ext)) return MediaCategory.Sidecar;
        return MediaCategory.Other;
    }

    private static void EnsureDestinationCapacity(string destRoot, long requiredBytes, bool autoCreate)
    {
        if (autoCreate)
            Directory.CreateDirectory(destRoot);

        var root = Path.GetPathRoot(Path.GetFullPath(destRoot))
                   ?? throw new InvalidOperationException($"Invalid destination root '{destRoot}'.");
        var drive = new DriveInfo(root);

        if (!drive.IsReady)
            throw new IOException($"Destination drive '{root}' is not ready.");

        if (drive.AvailableFreeSpace < requiredBytes)
        {
            var neededGb = requiredBytes / (1024d * 1024 * 1024);
            var freeGb = drive.AvailableFreeSpace / (1024d * 1024 * 1024);
            throw new IOException($"Insufficient destination disk space on {root}. Needed: {neededGb:F2} GB, Available: {freeGb:F2} GB.");
        }
    }

    private static void CleanupTempFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static void ReportProgress(
        IProgress<TransferProgressUpdate>? progress,
        BackupSessionRecord session,
        string fileName,
        int processed,
        long bytesTransferred,
        Stopwatch sw,
        string phase)
    {
        if (progress is null) return;
        var elapsedSec = Math.Max(0.05, sw.Elapsed.TotalSeconds);
        var mbps = (bytesTransferred / (1024d * 1024)) / elapsedSec;

        progress.Report(new TransferProgressUpdate(
            session.SessionId,
            fileName,
            processed,
            session.TotalFiles,
            bytesTransferred,
            session.TotalBytes,
            mbps,
            phase));
    }

    private static string AppendNote(string? existing, string addition) =>
        string.IsNullOrWhiteSpace(existing) ? addition : $"{existing} | {addition}";
}


