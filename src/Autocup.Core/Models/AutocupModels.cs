namespace Autocup.Core.Models;

public enum BackupMode
{
    FullContent,
    PhotosOnly,
    VideosOnly,
    SidecarsOnly,
    PhotosAndVideos
}

public enum DuplicatePolicy
{
    Skip,
    Rename
}

public enum SessionStatus
{
    Running,
    Completed,
    CompletedWithWarnings,
    Interrupted,
    Failed,
    Cancelled
}

public enum FileTransferOutcome
{
    Copied,
    SkippedDuplicate,
    RenamedDuplicate,
    IgnoredByRule,
    Failed
}

public enum MediaCategory
{
    Photo,
    Video,
    Sidecar,
    Other
}

public sealed record RemovableDriveInfo(
    string DriveLetter,
    string VolumeLabel,
    string FileSystem,
    string UniqueCardId,
    long TotalBytes,
    long FreeBytes,
    bool IsRemovableMedia,
    string CameraType = "UnknownCamera")
{
    public double TotalGigabytes => TotalBytes / (1024d * 1024 * 1024);
    public double UsedGigabytes => (TotalBytes - FreeBytes) / (1024d * 1024 * 1024);
    public string DisplayHeader => string.IsNullOrWhiteSpace(CameraType) || CameraType == "UnknownCamera"
        ? $"{VolumeLabel} ({DriveLetter.TrimEnd('\\')})"
        : $"{VolumeLabel} ({DriveLetter.TrimEnd('\\')}) • {CameraType}";
}

public sealed class CardProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string UniqueCardId { get; set; }
    public required string DisplayName { get; set; }
    public string? CustomDestinationRoot { get; set; }
    public string? CustomDateFormat { get; set; }
    public string? CustomFolderTemplate { get; set; }
    public BackupMode? OverrideBackupMode { get; set; }
    public DuplicatePolicy? OverrideDuplicatePolicy { get; set; }
    public bool FullAutoEnabled { get; set; }
    public bool AllowAutoFormat { get; set; }
    public DateTimeOffset LastSeenAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class IngestionRuleSet
{
    public string DefaultDestinationRoot { get; set; } = @"D:\Backups";
    public bool PromptBeforeBackup { get; set; } = true;
    public bool AutoCreateFolders { get; set; } = true;
    public bool AutoFormatCard { get; set; } = false;
    public bool AutoEjectCard { get; set; } = true;
    public bool VerifyChecksum { get; set; } = true;
    public bool CopyPhotos { get; set; } = true;
    public bool CopyVideos { get; set; } = true;
    public bool FullCardContent { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;

    public BackupMode Mode { get; set; } = BackupMode.PhotosAndVideos;
    public bool IncludeSidecars { get; set; } = true;

    public string DateFormat { get; set; } = "mm-dd-yy";
    public string FolderTemplate { get; set; } = @"{date}\{camera}\{card_name}\{media_type}";

    public DuplicatePolicy DuplicateAction { get; set; } = DuplicatePolicy.Skip;
    public bool UseChecksumForDuplicateMatch { get; set; } = false;
    public string DuplicateRenamePattern { get; set; } = "{name}_dup{n}{ext}";

    public HashSet<string> PhotoExtensions { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".tif", ".tiff",
        ".cr2", ".cr3", ".nef", ".arw", ".raf", ".orf", ".rw2", ".dng"
    };

    public HashSet<string> VideoExtensions { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mxf", ".braw", ".r3d", ".crm", ".avi", ".mkv"
    };

    public HashSet<string> SidecarExtensions { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xmp", ".thm", ".xml", ".lrv"
    };

    public HashSet<string> IgnoredFolderNames { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        "System Volume Information", "$RECYCLE.BIN", ".Trashes", ".Spotlight-V100"
    };
}

public sealed record TransferProgressUpdate(
    Guid SessionId,
    string CurrentFileName,
    int ProcessedFiles,
    int TotalFiles,
    long BytesCopied,
    long TotalBytes,
    double MegabytesPerSecond,
    string PhaseDescription);

public sealed class BackupSessionRecord
{
    public Guid SessionId { get; set; } = Guid.NewGuid();
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public SessionStatus Status { get; set; } = SessionStatus.Running;
    public required string CardName { get; set; }
    public required string CardIdentifier { get; set; }
    public required string SourceDrive { get; set; }
    public required string DestinationPath { get; set; }
    public BackupMode BackupMode { get; set; }
    public DuplicatePolicy DuplicatePolicy { get; set; }
    public int TotalFiles { get; set; }
    public int CopiedFiles { get; set; }
    public int SkippedFiles { get; set; }
    public int RenamedFiles { get; set; }
    public int FailedFiles { get; set; }
    public long TotalBytes { get; set; }
    public bool FormattedCard { get; set; }
    public bool EjectedCard { get; set; }
    public string? NotesOrError { get; set; }
    public List<FileTransferRecord> Files { get; set; } = [];
}

public sealed class FileTransferRecord
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }
    public required string FileName { get; set; }
    public required string SourceRelativePath { get; set; }
    public required string DestinationFullPath { get; set; }
    public MediaCategory MediaCategory { get; set; }
    public long FileSize { get; set; }
    public string? Checksum { get; set; }
    public FileTransferOutcome Outcome { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset ProcessedAt { get; set; } = DateTimeOffset.UtcNow;
}



