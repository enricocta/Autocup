using Autocup.Core.Abstractions;
using Autocup.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Autocup.Infrastructure.Persistence;

public sealed class AutocupDbContext(DbContextOptions<AutocupDbContext> options) : DbContext(options)
{
    public DbSet<BackupSessionRecord> Sessions => Set<BackupSessionRecord>();
    public DbSet<FileTransferRecord> FileRecords => Set<FileTransferRecord>();
    public DbSet<CardProfile> CardProfiles => Set<CardProfile>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BackupSessionRecord>(b =>
        {
            b.HasKey(x => x.SessionId);
            b.HasIndex(x => x.StartedAt);
            b.HasIndex(x => x.CardIdentifier);
            b.HasMany(x => x.Files)
             .WithOne()
             .HasForeignKey(f => f.SessionId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FileTransferRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.SessionId, x.Outcome });
            b.HasIndex(x => x.SourceRelativePath);
        });

        modelBuilder.Entity<CardProfile>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.UniqueCardId).IsUnique();
        });
    }
}

public sealed class SqliteHistoryRepository(IDbContextFactory<AutocupDbContext> dbFactory) : IHistoryRepository
{
    public async Task<CardProfile?> GetCardProfileAsync(string uniqueCardId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.CardProfiles.AsNoTracking()
            .FirstOrDefaultAsync(c => c.UniqueCardId == uniqueCardId, ct);
    }

    public async Task<List<CardProfile>> GetAllCardProfilesAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var profiles = await db.CardProfiles.AsNoTracking().ToListAsync(ct);
        return profiles.OrderByDescending(c => c.LastSeenAt).ToList();
    }

    public async Task UpsertCardProfileAsync(CardProfile profile, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.CardProfiles.FirstOrDefaultAsync(c => c.UniqueCardId == profile.UniqueCardId, ct);
        if (existing is null)
        {
            db.CardProfiles.Add(profile);
        }
        else
        {
            existing.DisplayName = profile.DisplayName;
            existing.CustomDestinationRoot = profile.CustomDestinationRoot;
            existing.CustomDateFormat = profile.CustomDateFormat;
            existing.CustomFolderTemplate = profile.CustomFolderTemplate;
            existing.OverrideBackupMode = profile.OverrideBackupMode;
            existing.OverrideDuplicatePolicy = profile.OverrideDuplicatePolicy;
            existing.FullAutoEnabled = profile.FullAutoEnabled;
            existing.AllowAutoFormat = profile.AllowAutoFormat;
            existing.LastSeenAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteCardProfileAsync(Guid id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entity = await db.CardProfiles.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (entity is not null)
        {
            db.CardProfiles.Remove(entity);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<int> GetDailySessionIndexAsync(string uniqueCardId, DateOnly localDate, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var startOfDay = new DateTimeOffset(localDate.ToDateTime(TimeOnly.MinValue), DateTimeOffset.Now.Offset);
        var endOfDay = startOfDay.AddDays(1);

        var timestamps = await db.Sessions.AsNoTracking()
            .Where(s => s.CardIdentifier == uniqueCardId)
            .Select(s => s.StartedAt)
            .ToListAsync(ct);

        var count = timestamps.Count(startedAt => startedAt >= startOfDay && startedAt < endOfDay);
        return count + 1;
    }

    public async Task<string?> GetFolderCardOwnerAsync(string cardFolderPath, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var normalizedPrefix = cardFolderPath.TrimEnd('\\') + "\\";

        var matches = await db.Sessions.AsNoTracking()
            .Where(s => s.DestinationPath.StartsWith(normalizedPrefix) || s.DestinationPath == cardFolderPath)
            .Select(s => new { s.CardIdentifier, s.StartedAt })
            .ToListAsync(ct);

        return matches
            .OrderByDescending(s => s.StartedAt)
            .Select(s => s.CardIdentifier)
            .FirstOrDefault();
    }

    public async Task<bool> WasFilePreviouslyBackedUpAsync(
        string uniqueCardId,
        string relativePath,
        long fileSize,
        string? sha256,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var query = from f in db.FileRecords.AsNoTracking()
                    join s in db.Sessions.AsNoTracking() on f.SessionId equals s.SessionId
                    where s.CardIdentifier == uniqueCardId
                          && f.SourceRelativePath == relativePath
                          && f.FileSize == fileSize
                          && (f.Outcome == FileTransferOutcome.Copied || f.Outcome == FileTransferOutcome.RenamedDuplicate)
                    select f;

        if (!string.IsNullOrEmpty(sha256))
            query = query.Where(f => f.Checksum == sha256);

        return await query.AnyAsync(ct);
    }

    public async Task CreateSessionAsync(BackupSessionRecord session, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.Sessions.Add(session);
        await db.SaveChangesAsync(ct);
    }

    public async Task AppendFileRecordAsync(FileTransferRecord record, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.FileRecords.Add(record);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateSessionAsync(BackupSessionRecord session, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.Sessions.Update(session);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<BackupSessionRecord>> SearchSessionsAsync(
        string? searchTerm,
        SessionStatus? statusFilter,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var query = db.Sessions.AsNoTracking().Include(s => s.Files).AsQueryable();

        if (statusFilter.HasValue)
            query = query.Where(s => s.Status == statusFilter.Value);

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim();
            query = query.Where(s =>
                s.CardName.Contains(term) ||
                s.CardIdentifier.Contains(term) ||
                s.DestinationPath.Contains(term) ||
                s.Files.Any(f => f.FileName.Contains(term)));
        }

        var results = await query.ToListAsync(ct);
        return results.OrderByDescending(s => s.StartedAt).Take(100).ToList();
    }
}
