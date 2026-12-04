namespace SaveBackupManager.Core.Models;

public sealed record TransferProgress(
    int ProcessedFiles,
    int TotalFiles,
    long ProcessedBytes,
    long TotalBytes,
    string? CurrentFile);

public sealed record LockCheckResult(
    bool IsBlocked,
    IReadOnlyList<string> RunningProcesses,
    IReadOnlyList<string> LockedFiles)
{
    public static LockCheckResult Clear { get; } = new(false, [], []);
}

public enum BackupPrecheckStatus
{
    Ready,
    DuplicateDetected,
    BlockedByLock,
    SourceNotFound
}

public sealed record BackupPrecheckResult(
    BackupPrecheckStatus Status,
    string? LiveContentHash,
    SnapshotInfo? LatestSnapshot,
    LockCheckResult? LockCheck);

public sealed record BackupResult(
    bool Succeeded,
    SnapshotInfo? Snapshot,
    string? ErrorMessage);

public sealed record RestoreResult(
    bool Succeeded,
    SnapshotInfo? PreRestoreSnapshot,
    string? ErrorMessage,
    string? RestoredOutputPath = null);

public sealed record ManifestUpdateResult(
    bool Succeeded,
    int GameCount,
    DateTimeOffset? UpdatedAtUtc,
    string? ErrorMessage);
