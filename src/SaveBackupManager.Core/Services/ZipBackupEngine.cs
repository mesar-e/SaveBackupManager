using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Storage;

namespace SaveBackupManager.Core.Services;

public sealed class ZipBackupEngine : IBackupEngine
{
    public const string MetadataEntryName = "__sbm_meta.json";
    private const string SlotsPrefix = "slots/";
    private const int BufferSize = 81920;

    private static readonly DateTimeOffset DosMinTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DosMaxTimestamp = new(2107, 12, 31, 23, 59, 58, TimeSpan.Zero);

    private readonly IPathResolver _pathResolver;
    private readonly IContentHasher _contentHasher;
    private readonly IProcessLockChecker _processLockChecker;
    private readonly Func<DateTimeOffset> _clock;

    public ZipBackupEngine(
        IPathResolver pathResolver,
        IContentHasher contentHasher,
        IProcessLockChecker processLockChecker,
        Func<DateTimeOffset>? clock = null)
    {
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
        _contentHasher = contentHasher ?? throw new ArgumentNullException(nameof(contentHasher));
        _processLockChecker = processLockChecker ?? throw new ArgumentNullException(nameof(processLockChecker));
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public static string GetProfileDirectory(GameEntry game, string profileName, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);

        return Path.Combine(
            settings.BackupRootPath,
            PathSanitizer.SanitizeSegment(game.Name),
            PathSanitizer.SanitizeSegment(profileName, "Default"));
    }

    public static DateTimeOffset ClampDosTimestamp(DateTimeOffset value)
    {
        if (value < DosMinTimestamp)
        {
            return DosMinTimestamp;
        }

        if (value > DosMaxTimestamp)
        {
            return DosMaxTimestamp;
        }

        return value;
    }

    public async Task<BackupPrecheckResult> PrecheckBackupAsync(
        GameEntry game,
        string profileName,
        AppSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);

        var resolvedPaths = _pathResolver.ResolvePaths(game.SavePaths);
        if (!resolvedPaths.Any(p => File.Exists(p) || Directory.Exists(p)))
        {
            return new BackupPrecheckResult(BackupPrecheckStatus.SourceNotFound, null, null, null);
        }

        var lockResult = await _processLockChecker.CheckAsync(
            settings.CheckRunningProcesses ? game.ProcessNames : [],
            resolvedPaths,
            requireWriteAccess: false,
            ct).ConfigureAwait(false);

        if (lockResult.IsBlocked)
        {
            return new BackupPrecheckResult(BackupPrecheckStatus.BlockedByLock, null, null, lockResult);
        }

        var liveHash = await _contentHasher.ComputeHashAsync(resolvedPaths, ct).ConfigureAwait(false);
        var snapshots = await ListSnapshotsAsync(game, profileName, settings, ct).ConfigureAwait(false);
        var latest = snapshots.FirstOrDefault();

        if (latest is not null &&
            string.Equals(liveHash, latest.Metadata.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            return new BackupPrecheckResult(BackupPrecheckStatus.DuplicateDetected, liveHash, latest, null);
        }

        return new BackupPrecheckResult(BackupPrecheckStatus.Ready, liveHash, latest, null);
    }

    public async Task<BackupResult> CreateBackupAsync(
        GameEntry game,
        string profileName,
        AppSettings settings,
        string? note = null,
        bool isPreRestore = false,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);

        var resolvedPaths = _pathResolver.ResolvePaths(game.SavePaths);
        if (!resolvedPaths.Any(p => File.Exists(p) || Directory.Exists(p)))
        {
            return new BackupResult(false, null, "No live save paths exist on disk.");
        }

        var files = new List<SourceFileEntry>();
        var slots = new List<SnapshotSlotMapping>();
        long totalBytes = 0;

        for (var slotIndex = 0; slotIndex < resolvedPaths.Count; slotIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var slotPath = resolvedPaths[slotIndex];

            if (File.Exists(slotPath))
            {
                slots.Add(new SnapshotSlotMapping(slotIndex, slotPath));
                var info = new FileInfo(slotPath);
                totalBytes += info.Length;
                files.Add(new SourceFileEntry(slotIndex, slotPath, Path.GetFileName(slotPath), info.Length));
            }
            else if (Directory.Exists(slotPath))
            {
                slots.Add(new SnapshotSlotMapping(slotIndex, slotPath));
                var slotFiles = Directory.EnumerateFiles(slotPath, "*", SearchOption.AllDirectories)
                    .Select(fullPath => (
                        FullPath: fullPath,
                        RelativePath: Path.GetRelativePath(slotPath, fullPath).Replace('\\', '/')))
                    .OrderBy(entry => entry.RelativePath, StringComparer.Ordinal);

                foreach (var item in slotFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    var info = new FileInfo(item.FullPath);
                    totalBytes += info.Length;
                    files.Add(new SourceFileEntry(slotIndex, item.FullPath, item.RelativePath, info.Length));
                }
            }
        }

        var contentHash = await _contentHasher.ComputeHashAsync(resolvedPaths, ct).ConfigureAwait(false);
        var now = _clock();
        var profileDir = GetProfileDirectory(game, profileName, settings);
        Directory.CreateDirectory(profileDir);

        var (snapshotId, finalZipPath, tmpZipPath) = AllocateSnapshotTarget(profileDir, now, isPreRestore);
        var normalizedProfile = string.IsNullOrWhiteSpace(profileName) ? "Default" : profileName.Trim();

        var metadata = new SnapshotMetadata
        {
            SchemaVersion = 1,
            SnapshotId = snapshotId,
            GameId = game.Id,
            GameName = game.Name,
            ProfileName = normalizedProfile,
            CreatedAtUtc = now.ToUniversalTime(),
            ContentHash = contentHash,
            FileCount = files.Count,
            UncompressedBytes = totalBytes,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            IsPreRestore = isPreRestore,
            Slots = slots
        };

        var buffer = new byte[BufferSize];
        var processedFiles = 0;
        long processedBytes = 0;

        try
        {
            await using (var zipStream = new FileStream(
                tmpZipPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                BufferSize,
                useAsync: true))
            {
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
                {
                    foreach (var file in files)
                    {
                        ct.ThrowIfCancellationRequested();

                        var entryName = $"{SlotsPrefix}{file.SlotIndex}/{file.RelativePath}";
                        var entry = archive.CreateEntry(entryName, settings.CompressionLevel);
                        entry.LastWriteTime = ClampDosTimestamp(new DateTimeOffset(File.GetLastWriteTime(file.FullPath)));

                        await using (var sourceStream = new FileStream(
                            file.FullPath,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.ReadWrite,
                            BufferSize,
                            useAsync: true))
                        await using (var entryStream = entry.Open())
                        {
                            int bytesRead;
                            while ((bytesRead = await sourceStream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                await entryStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                                processedBytes += bytesRead;
                                progress?.Report(new TransferProgress(
                                    processedFiles,
                                    files.Count,
                                    processedBytes,
                                    totalBytes,
                                    file.RelativePath));
                            }
                        }

                        processedFiles++;
                        progress?.Report(new TransferProgress(
                            processedFiles,
                            files.Count,
                            processedBytes,
                            totalBytes,
                            file.RelativePath));
                    }

                    var metaEntry = archive.CreateEntry(MetadataEntryName, CompressionLevel.Fastest);
                    await using (var metaStream = metaEntry.Open())
                    {
                        await JsonSerializer.SerializeAsync(metaStream, metadata, AtomicJsonStorage.DefaultOptions, ct)
                            .ConfigureAwait(false);
                    }
                }
            }

            File.Move(tmpZipPath, finalZipPath, overwrite: false);
            var compressedBytes = new FileInfo(finalZipPath).Length;
            return new BackupResult(true, new SnapshotInfo(metadata, finalZipPath, compressedBytes), null);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tmpZipPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tmpZipPath);
            return new BackupResult(false, null, ex.Message);
        }
    }

    public async Task<IReadOnlyList<SnapshotInfo>> ListSnapshotsAsync(
        GameEntry game,
        string profileName,
        AppSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);

        var profileDir = GetProfileDirectory(game, profileName, settings);
        if (!Directory.Exists(profileDir))
        {
            return [];
        }

        return await Task.Run(() =>
        {
            var results = new List<SnapshotInfo>();

            foreach (var zipPath in Directory.EnumerateFiles(profileDir, "*.zip", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();

                try
                {
                    using var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
                    var metaEntry = archive.GetEntry(MetadataEntryName);
                    if (metaEntry is null)
                    {
                        continue;
                    }

                    using var metaStream = metaEntry.Open();
                    var metadata = JsonSerializer.Deserialize<SnapshotMetadata>(
                        metaStream,
                        AtomicJsonStorage.DefaultOptions);

                    if (metadata is null || string.IsNullOrWhiteSpace(metadata.SnapshotId))
                    {
                        continue;
                    }

                    results.Add(new SnapshotInfo(metadata, zipPath, new FileInfo(zipPath).Length));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Skip corrupt or unreadable archives.
                }
            }

            results.Sort((a, b) =>
            {
                var dateCompare = b.Metadata.CreatedAtUtc.CompareTo(a.Metadata.CreatedAtUtc);
                return dateCompare != 0
                    ? dateCompare
                    : StringComparer.Ordinal.Compare(b.Metadata.SnapshotId, a.Metadata.SnapshotId);
            });

            return (IReadOnlyList<SnapshotInfo>)results;
        }, ct).ConfigureAwait(false);
    }

    public async Task<RestoreResult> RestoreSnapshotAsync(
        GameEntry game,
        SnapshotInfo snapshot,
        AppSettings settings,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(settings);

        if (!File.Exists(snapshot.ArchivePath))
        {
            return new RestoreResult(false, null, "Snapshot archive file does not exist.");
        }

        var resolvedGamePaths = _pathResolver.ResolvePaths(game.SavePaths);
        var lockCheckPaths = BuildLockCheckPaths(resolvedGamePaths, snapshot.Metadata.Slots);

        if (lockCheckPaths.Count == 0)
        {
            return new RestoreResult(false, null, "No target save paths could be resolved for restore.");
        }

        var lockResult = await _processLockChecker.CheckAsync(
            settings.CheckRunningProcesses ? game.ProcessNames : [],
            lockCheckPaths,
            requireWriteAccess: true,
            ct).ConfigureAwait(false);

        if (lockResult.IsBlocked)
        {
            return new RestoreResult(false, null, BuildLockErrorMessage(lockResult));
        }

        SnapshotMetadata metadata;
        IReadOnlyDictionary<int, string> slotTargets;
        IReadOnlyList<PlannedExtractionEntry> plannedEntries;

        try
        {
            await using var validateStream = new FileStream(
                snapshot.ArchivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                useAsync: true);
            using var validateArchive = new ZipArchive(validateStream, ZipArchiveMode.Read, leaveOpen: false);

            metadata = ReadAndValidateMetadata(validateArchive);
            slotTargets = BuildLiveSlotTargets(metadata, resolvedGamePaths);
            (_, plannedEntries) = ValidateAndPlanRestore(validateArchive, slotTargets);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new RestoreResult(false, null, ex.Message);
        }

        var targetPaths = slotTargets.Values.Distinct(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToList();

        SnapshotInfo? preRestoreSnapshot = null;
        if (HasAnyLiveFiles(targetPaths))
        {
            var preRestoreGame = game with
            {
                SavePaths = resolvedGamePaths.Count > 0 ? resolvedGamePaths.ToList() : targetPaths
            };

            var preRestoreResult = await CreateBackupAsync(
                preRestoreGame,
                metadata.ProfileName,
                settings,
                note: "Automatic pre-restore backup",
                isPreRestore: true,
                progress: null,
                ct: ct).ConfigureAwait(false);

            if (!preRestoreResult.Succeeded)
            {
                return new RestoreResult(
                    false,
                    null,
                    $"Pre-restore backup failed: {preRestoreResult.ErrorMessage}");
            }

            preRestoreSnapshot = preRestoreResult.Snapshot;
        }

        try
        {
            await using var restoreStream = new FileStream(
                snapshot.ArchivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                useAsync: true);
            using var restoreArchive = new ZipArchive(restoreStream, ZipArchiveMode.Read, leaveOpen: false);

            await ExecuteCleanReplaceAsync(
                restoreArchive,
                slotTargets,
                plannedEntries,
                progress,
                ct).ConfigureAwait(false);

            return new RestoreResult(true, preRestoreSnapshot, null, targetPaths.FirstOrDefault());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new RestoreResult(false, preRestoreSnapshot, ex.Message);
        }
    }

    public async Task<RestoreResult> RestoreToSandboxAsync(
        GameEntry game,
        SnapshotInfo snapshot,
        string sandboxRootPath,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (string.IsNullOrWhiteSpace(sandboxRootPath))
        {
            return new RestoreResult(false, null, "Sandbox output path cannot be empty.");
        }

        if (!File.Exists(snapshot.ArchivePath))
        {
            return new RestoreResult(false, null, "Snapshot archive file does not exist.");
        }

        try
        {
            await using var stream = new FileStream(
                snapshot.ArchivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                useAsync: true);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

            var metadata = ReadAndValidateMetadata(archive);
            var sandboxSessionDir = Path.Combine(
                sandboxRootPath,
                PathSanitizer.SanitizeSegment(game.Name));

            var slotTargets = BuildSandboxSlotTargets(metadata, sandboxSessionDir);

            var (_, plannedEntries) = ValidateAndPlanRestore(archive, slotTargets);
            await ExecuteCleanReplaceAsync(archive, slotTargets, plannedEntries, progress, ct)
                .ConfigureAwait(false);

            return new RestoreResult(true, null, null, sandboxSessionDir);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new RestoreResult(false, null, ex.Message);
        }
    }

    public Task DeleteSnapshotAsync(SnapshotInfo snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();

        if (File.Exists(snapshot.ArchivePath))
        {
            File.Delete(snapshot.ArchivePath);
        }

        return Task.CompletedTask;
    }

    public async Task<SnapshotInfo> UpdateSnapshotNoteAsync(
        SnapshotInfo snapshot,
        string? note,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!File.Exists(snapshot.ArchivePath))
        {
            throw new FileNotFoundException("Snapshot archive file does not exist.", snapshot.ArchivePath);
        }

        var normalizedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var updatedMetadata = snapshot.Metadata with { Note = normalizedNote };
        var tmpPath = snapshot.ArchivePath + ".tmp";
        var buffer = new byte[BufferSize];

        try
        {
            await using (var sourceStream = new FileStream(
                snapshot.ArchivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                useAsync: true))
            using (var sourceArchive = new ZipArchive(sourceStream, ZipArchiveMode.Read, leaveOpen: false))
            await using (var destStream = new FileStream(
                tmpPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                useAsync: true))
            using (var destArchive = new ZipArchive(destStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                foreach (var entry in sourceArchive.Entries)
                {
                    ct.ThrowIfCancellationRequested();

                    if (string.Equals(entry.FullName, MetadataEntryName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var newEntry = destArchive.CreateEntry(entry.FullName, CompressionLevel.Fastest);
                    newEntry.LastWriteTime = ClampDosTimestamp(entry.LastWriteTime);

                    if (!entry.FullName.EndsWith('/'))
                    {
                        await using var entrySource = entry.Open();
                        await using var entryDest = newEntry.Open();
                        int bytesRead;
                        while ((bytesRead = await entrySource.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            await entryDest.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                        }
                    }
                }

                var metaEntry = destArchive.CreateEntry(MetadataEntryName, CompressionLevel.Fastest);
                await using var metaStream = metaEntry.Open();
                await JsonSerializer.SerializeAsync(metaStream, updatedMetadata, AtomicJsonStorage.DefaultOptions, ct)
                    .ConfigureAwait(false);
            }

            File.Move(tmpPath, snapshot.ArchivePath, overwrite: true);
            return new SnapshotInfo(
                updatedMetadata,
                snapshot.ArchivePath,
                new FileInfo(snapshot.ArchivePath).Length);
        }
        catch
        {
            TryDeleteFile(tmpPath);
            throw;
        }
    }

    private static (string SnapshotId, string FinalZipPath, string TmpZipPath) AllocateSnapshotTarget(
        string profileDir,
        DateTimeOffset localTimestamp,
        bool isPreRestore)
    {
        var baseStem = localTimestamp.ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)
            + (isPreRestore ? "_pre-restore" : string.Empty);

        var suffix = 1;
        while (true)
        {
            var snapshotId = suffix == 1 ? baseStem : $"{baseStem}_{suffix}";
            var finalZipPath = Path.Combine(profileDir, snapshotId + ".zip");
            var tmpZipPath = finalZipPath + ".tmp";

            if (!File.Exists(finalZipPath) && !File.Exists(tmpZipPath))
            {
                return (snapshotId, finalZipPath, tmpZipPath);
            }

            suffix++;
        }
    }

    private static SnapshotMetadata ReadAndValidateMetadata(ZipArchive archive)
    {
        var metaEntry = archive.GetEntry(MetadataEntryName)
            ?? throw new InvalidDataException($"Snapshot archive is missing '{MetadataEntryName}'.");

        using var metaStream = metaEntry.Open();
        var metadata = JsonSerializer.Deserialize<SnapshotMetadata>(metaStream, AtomicJsonStorage.DefaultOptions);

        if (metadata is null || metadata.Slots.Count == 0 || string.IsNullOrWhiteSpace(metadata.SnapshotId))
        {
            throw new InvalidDataException($"Snapshot archive '{MetadataEntryName}' is invalid or has no slot mappings.");
        }

        return metadata;
    }

    private IReadOnlyList<string> BuildLockCheckPaths(
        IReadOnlyList<string> resolvedGamePaths,
        IReadOnlyList<SnapshotSlotMapping> slots)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var result = new List<string>();

        foreach (var path in resolvedGamePaths)
        {
            if (seen.Add(path))
            {
                result.Add(path);
            }
        }

        foreach (var slot in slots)
        {
            foreach (var resolved in _pathResolver.ResolvePaths([slot.OriginalPath]))
            {
                if (seen.Add(resolved))
                {
                    result.Add(resolved);
                }
            }
        }

        return result;
    }

    private Dictionary<int, string> BuildLiveSlotTargets(
        SnapshotMetadata metadata,
        IReadOnlyList<string> resolvedGamePaths)
    {
        var targets = new Dictionary<int, string>();

        foreach (var slot in metadata.Slots)
        {
            string? resolved = null;
            if (slot.Index >= 0 && slot.Index < resolvedGamePaths.Count)
            {
                resolved = resolvedGamePaths[slot.Index];
            }
            else
            {
                resolved = _pathResolver.ResolvePaths([slot.OriginalPath]).FirstOrDefault();
            }

            if (string.IsNullOrWhiteSpace(resolved))
            {
                throw new InvalidDataException($"Cannot resolve live target directory for slot {slot.Index}.");
            }

            targets[slot.Index] = Path.GetFullPath(resolved);
        }

        return targets;
    }

    private static Dictionary<int, string> BuildSandboxSlotTargets(
        SnapshotMetadata metadata,
        string sandboxSessionDir)
    {
        var targets = new Dictionary<int, string>();
        if (metadata.Slots.Count == 1)
        {
            var singleSlot = metadata.Slots[0];
            targets[singleSlot.Index] = Path.GetFullPath(sandboxSessionDir);
            return targets;
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var usedLeaves = new HashSet<string>(comparer);

        foreach (var slot in metadata.Slots.OrderBy(s => s.Index))
        {
            var trimmedOriginal = slot.OriginalPath
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rawLeaf = Path.GetFileName(trimmedOriginal);
            var leafName = PathSanitizer.SanitizeSegment(rawLeaf, $"slot_{slot.Index}");

            if (!usedLeaves.Add(leafName))
            {
                leafName = $"{leafName}_slot{slot.Index}";
                usedLeaves.Add(leafName);
            }

            targets[slot.Index] = Path.GetFullPath(Path.Combine(sandboxSessionDir, leafName));
        }

        return targets;
    }

    private static (SnapshotMetadata Metadata, List<PlannedExtractionEntry> Entries) ValidateAndPlanRestore(
        ZipArchive archive,
        IReadOnlyDictionary<int, string> slotTargets)
    {
        var metadata = ReadAndValidateMetadata(archive);
        var entries = new List<PlannedExtractionEntry>();
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var entry in archive.Entries)
        {
            if (string.Equals(entry.FullName, MetadataEntryName, StringComparison.Ordinal))
            {
                continue;
            }

            if (!entry.FullName.StartsWith(SlotsPrefix, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Unexpected archive entry outside '{SlotsPrefix}': '{entry.FullName}'.");
            }

            var remainder = entry.FullName[SlotsPrefix.Length..];
            var slashIndex = remainder.IndexOf('/');
            if (slashIndex <= 0)
            {
                throw new InvalidDataException($"Malformed slot entry path: '{entry.FullName}'.");
            }

            var slotIndexSegment = remainder[..slashIndex];
            if (!int.TryParse(slotIndexSegment, NumberStyles.None, CultureInfo.InvariantCulture, out var slotIndex) ||
                !slotTargets.TryGetValue(slotIndex, out var slotRoot))
            {
                throw new InvalidDataException($"Archive entry references unknown slot '{slotIndexSegment}': '{entry.FullName}'.");
            }

            var relativePath = remainder[(slashIndex + 1)..];
            var isDirectoryEntry = entry.FullName.EndsWith('/');

            if (!isDirectoryEntry && string.IsNullOrWhiteSpace(relativePath))
            {
                throw new InvalidDataException($"Archive file entry has empty relative path: '{entry.FullName}'.");
            }

            if (relativePath.StartsWith('/') ||
                relativePath.StartsWith('\\') ||
                Path.IsPathRooted(relativePath) ||
                relativePath.Contains(':'))
            {
                throw new InvalidDataException($"Rooted or drive-qualified path detected in entry '{entry.FullName}'.");
            }

            var segments = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(s => s is ".." or "."))
            {
                throw new InvalidDataException($"Path traversal segment detected in entry '{entry.FullName}'.");
            }

            if (isDirectoryEntry)
            {
                continue;
            }

            var slotRootFullPath = Path.GetFullPath(slotRoot);
            var normalizedRoot = slotRootFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var destPath = Path.GetFullPath(
                Path.Combine(slotRootFullPath, relativePath.Replace('/', Path.DirectorySeparatorChar)));

            if (!destPath.StartsWith(normalizedRoot, pathComparison))
            {
                throw new InvalidDataException($"Zip-Slip violation detected in entry '{entry.FullName}'.");
            }

            entries.Add(new PlannedExtractionEntry(
                entry.FullName,
                slotIndex,
                relativePath,
                destPath,
                entry.Length,
                entry.LastWriteTime));
        }

        return (metadata, entries);
    }

    private static async Task ExecuteCleanReplaceAsync(
        ZipArchive archive,
        IReadOnlyDictionary<int, string> slotTargets,
        IReadOnlyList<PlannedExtractionEntry> plannedEntries,
        IProgress<TransferProgress>? progress,
        CancellationToken ct)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var (slotIndex, slotRoot) in slotTargets)
        {
            ct.ThrowIfCancellationRequested();

            var slotRootFull = Path.GetFullPath(slotRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Directory.CreateDirectory(slotRootFull);

            var plannedFiles = new HashSet<string>(comparer);
            var plannedDirs = new HashSet<string>(comparer) { slotRootFull };

            foreach (var planned in plannedEntries)
            {
                if (planned.SlotIndex != slotIndex)
                {
                    continue;
                }

                plannedFiles.Add(planned.DestinationPath);
                var dir = Path.GetDirectoryName(planned.DestinationPath);
                while (!string.IsNullOrEmpty(dir))
                {
                    var normalizedDir = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!plannedDirs.Add(normalizedDir) ||
                        string.Equals(normalizedDir, slotRootFull, comparison))
                    {
                        break;
                    }

                    dir = Path.GetDirectoryName(normalizedDir);
                }
            }

            foreach (var existingFile in Directory.EnumerateFiles(slotRootFull, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var fullExisting = Path.GetFullPath(existingFile);
                if (!plannedFiles.Contains(fullExisting))
                {
                    ClearReadOnlyIfSet(fullExisting);
                    File.Delete(fullExisting);
                }
            }

            var existingDirs = Directory.EnumerateDirectories(slotRootFull, "*", SearchOption.AllDirectories)
                .Select(d => Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                .OrderByDescending(d => d.Length)
                .ToList();

            foreach (var existingDir in existingDirs)
            {
                ct.ThrowIfCancellationRequested();
                if (!plannedDirs.Contains(existingDir) && !Directory.EnumerateFileSystemEntries(existingDir).Any())
                {
                    ClearReadOnlyIfSet(existingDir);
                    Directory.Delete(existingDir, recursive: false);
                }
            }
        }

        var totalBytes = plannedEntries.Sum(e => e.UncompressedLength);
        var buffer = new byte[BufferSize];
        var processedFiles = 0;
        long processedBytes = 0;

        foreach (var planned in plannedEntries)
        {
            ct.ThrowIfCancellationRequested();

            var entry = archive.GetEntry(planned.EntryFullName)
                ?? throw new InvalidDataException($"Missing archive entry '{planned.EntryFullName}'.");

            var parentDir = Path.GetDirectoryName(planned.DestinationPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            if (File.Exists(planned.DestinationPath))
            {
                ClearReadOnlyIfSet(planned.DestinationPath);
            }

            await using (var entryStream = entry.Open())
            await using (var destStream = new FileStream(
                planned.DestinationPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                useAsync: true))
            {
                int bytesRead;
                while ((bytesRead = await entryStream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    await destStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                    processedBytes += bytesRead;
                    progress?.Report(new TransferProgress(
                        processedFiles,
                        plannedEntries.Count,
                        processedBytes,
                        totalBytes,
                        planned.RelativePath));
                }
            }

            File.SetLastWriteTime(planned.DestinationPath, planned.LastWriteTime.LocalDateTime);

            processedFiles++;
            progress?.Report(new TransferProgress(
                processedFiles,
                plannedEntries.Count,
                processedBytes,
                totalBytes,
                planned.RelativePath));
        }
    }

    private static bool HasAnyLiveFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                return true;
            }

            if (Directory.Exists(path) && Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any())
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildLockErrorMessage(LockCheckResult lockResult)
    {
        var parts = new List<string>();
        if (lockResult.RunningProcesses.Count > 0)
        {
            parts.Add($"Running process(es): {string.Join(", ", lockResult.RunningProcesses)}");
        }

        if (lockResult.LockedFiles.Count > 0)
        {
            parts.Add($"Locked file(s): {lockResult.LockedFiles.Count}");
        }

        return parts.Count > 0
            ? string.Join("; ", parts)
            : "Target save files are currently locked.";
    }

    private static void ClearReadOnlyIfSet(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }
        }
        catch
        {
            // Let the subsequent Delete/Open surface any real access failure.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    private sealed record SourceFileEntry(
        int SlotIndex,
        string FullPath,
        string RelativePath,
        long Length);

    private sealed record PlannedExtractionEntry(
        string EntryFullName,
        int SlotIndex,
        string RelativePath,
        string DestinationPath,
        long UncompressedLength,
        DateTimeOffset LastWriteTime);
}
