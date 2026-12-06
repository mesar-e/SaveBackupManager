using SaveBackupManager.Core.Models;

namespace SaveBackupManager.Core.Abstractions;

public interface IPathResolver
{
    IReadOnlyList<string> ResolvePaths(IEnumerable<string> templates);
}

public interface IContentHasher
{
    Task<string> ComputeHashAsync(IReadOnlyList<string> resolvedSavePaths, CancellationToken ct = default);
}

public interface IProcessLockChecker
{
    Task<LockCheckResult> CheckAsync(
        IEnumerable<string> processNames,
        IReadOnlyList<string> resolvedSavePaths,
        bool requireWriteAccess,
        CancellationToken ct = default);
}

public interface IBackupEngine
{
    Task<BackupPrecheckResult> PrecheckBackupAsync(
        GameEntry game,
        string profileName,
        AppSettings settings,
        CancellationToken ct = default);

    Task<BackupResult> CreateBackupAsync(
        GameEntry game,
        string profileName,
        AppSettings settings,
        string? note = null,
        bool isPreRestore = false,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<SnapshotInfo>> ListSnapshotsAsync(
        GameEntry game,
        string profileName,
        AppSettings settings,
        CancellationToken ct = default);

    Task<RestoreResult> RestoreSnapshotAsync(
        GameEntry game,
        SnapshotInfo snapshot,
        AppSettings settings,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default);

    Task<RestoreResult> RestoreToSandboxAsync(
        GameEntry game,
        SnapshotInfo snapshot,
        string sandboxRootPath,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default);

    Task DeleteSnapshotAsync(SnapshotInfo snapshot, CancellationToken ct = default);

    Task<SnapshotInfo> UpdateSnapshotNoteAsync(
        SnapshotInfo snapshot,
        string? note,
        CancellationToken ct = default);
}

public interface ISettingsStore
{
    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
}

public interface IGameLibraryStore
{
    Task<IReadOnlyList<GameEntry>> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(IReadOnlyList<GameEntry> games, CancellationToken ct = default);
}

public interface IManifestRepository
{
    Task<ManifestFile> LoadAsync(CancellationToken ct = default);
    Task<ManifestUpdateResult> UpdateFromRemoteAsync(
        AppSettings settings,
        ISettingsStore settingsStore,
        CancellationToken ct = default);
}

public interface IGameDiscoveryService
{
    Task<IReadOnlyList<GameEntry>> DiscoverAndMergeAsync(
        IReadOnlyList<GameEntry> existingGames,
        AppSettings settings,
        CancellationToken ct = default);
}

public interface ICoverArtService
{
    Task<string?> ResolveCoverImagePathAsync(GameEntry game, CancellationToken ct = default);
}
