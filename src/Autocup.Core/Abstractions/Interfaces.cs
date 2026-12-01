using Autocup.Core.Models;

namespace Autocup.Core.Abstractions;

public interface IHistoryRepository
{
    Task<CardProfile?> GetCardProfileAsync(string uniqueCardId, CancellationToken ct);
    Task<List<CardProfile>> GetAllCardProfilesAsync(CancellationToken ct);
    Task UpsertCardProfileAsync(CardProfile profile, CancellationToken ct);
    Task DeleteCardProfileAsync(Guid id, CancellationToken ct);
    Task<int> GetDailySessionIndexAsync(string uniqueCardId, DateOnly localDate, CancellationToken ct);
    Task<string?> GetFolderCardOwnerAsync(string cardFolderPath, CancellationToken ct);
    Task<bool> WasFilePreviouslyBackedUpAsync(string uniqueCardId, string relativePath, long fileSize, string? sha256, CancellationToken ct);
    Task CreateSessionAsync(BackupSessionRecord session, CancellationToken ct);
    Task AppendFileRecordAsync(FileTransferRecord record, CancellationToken ct);
    Task UpdateSessionAsync(BackupSessionRecord session, CancellationToken ct);
    Task<List<BackupSessionRecord>> SearchSessionsAsync(string? searchTerm, SessionStatus? statusFilter, CancellationToken ct);
}

public interface ISafeVolumeService
{
    Task<(bool Success, string Message)> FormatRemovableVolumeAsync(string driveLetter, string newVolumeLabel, CancellationToken ct);
    Task<(bool Success, string Message)> EjectRemovableVolumeAsync(string driveLetter, CancellationToken ct);
}
