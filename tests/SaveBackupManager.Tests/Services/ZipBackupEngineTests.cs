using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Services;
using SaveBackupManager.Tests.Helpers;

namespace SaveBackupManager.Tests.Services;

public sealed class ZipBackupEngineTests
{
    private static ZipBackupEngine CreateEngine(Func<DateTimeOffset>? clock = null) =>
        new(
            new PathResolver(new PathResolverEnvironment()),
            new Sha256ContentHasher(),
            new ProcessLockChecker(() => []),
            clock);

    private static (GameEntry Game, AppSettings Settings, string SaveDir, string BackupRoot) CreateBasicSetup(
        TempDirectoryFixture fixture,
        string gameName = "Cyberpunk 2077")
    {
        var saveDir = fixture.CreateSubDirectory("LiveSaves", gameName);
        var backupRoot = fixture.CreateSubDirectory("Backups");

        var game = new GameEntry
        {
            Id = PathSanitizer.CreateSlug(gameName),
            Name = gameName,
            SavePaths = [saveDir],
            ProcessNames = ["Cyberpunk2077"],
            ActiveProfile = "Default",
            Profiles = ["Default"]
        };

        var settings = new AppSettings
        {
            BackupRootPath = backupRoot,
            CompressionLevel = CompressionLevel.Fastest,
            CheckRunningProcesses = true
        };

        return (game, settings, saveDir, backupRoot);
    }

    [Fact]
    public async Task CreateBackupAsync_CreatesAtomicZipWithMetadataAndPreservesTimestamp()
    {
        using var fixture = new TempDirectoryFixture();
        var fixedNow = new DateTimeOffset(2026, 11, 30, 20, 15, 4, TimeSpan.FromHours(3));
        var engine = CreateEngine(() => fixedNow);
        var (game, settings, saveDir, backupRoot) = CreateBasicSetup(fixture);

        var file1 = Path.Combine(saveDir, "sav.dat");
        var file2 = Path.Combine(saveDir, "nested", "meta.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file2)!);
        await File.WriteAllBytesAsync(file1, [1, 2, 3, 4, 5]);
        await File.WriteAllTextAsync(file2, "{\"level\":42}");

        var expectedTimestamp = new DateTime(2025, 5, 10, 14, 30, 20, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file1, expectedTimestamp);

        var result = await engine.CreateBackupAsync(game, "Default", settings, note: "  Before finale  ");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.ErrorMessage);

        var expectedStem = fixedNow.ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var expectedZipPath = Path.Combine(backupRoot, "Cyberpunk 2077", "Default", expectedStem + ".zip");
        Assert.Equal(expectedZipPath, result.Snapshot.ArchivePath);
        Assert.True(File.Exists(expectedZipPath));
        Assert.False(File.Exists(expectedZipPath + ".tmp"));

        Assert.Equal(2, result.Snapshot.Metadata.FileCount);
        Assert.Equal(5 + "{\"level\":42}".Length, result.Snapshot.Metadata.UncompressedBytes);
        Assert.Equal("Before finale", result.Snapshot.Metadata.Note);
        Assert.False(result.Snapshot.Metadata.IsPreRestore);
        Assert.Equal(64, result.Snapshot.Metadata.ContentHash.Length);
        Assert.Single(result.Snapshot.Metadata.Slots);
        Assert.Equal(saveDir, result.Snapshot.Metadata.Slots[0].OriginalPath);

        using var archive = ZipFile.OpenRead(expectedZipPath);
        var metaEntry = archive.GetEntry(ZipBackupEngine.MetadataEntryName);
        var savEntry = archive.GetEntry("slots/0/sav.dat");
        Assert.NotNull(metaEntry);
        Assert.NotNull(savEntry);
        Assert.NotNull(archive.GetEntry("slots/0/nested/meta.json"));
        Assert.InRange(Math.Abs((savEntry.LastWriteTime.UtcDateTime - expectedTimestamp).TotalSeconds), 0, 2.0);
    }

    [Fact]
    public async Task CreateBackupAsync_WhenCancelled_DeletesTmpAndLeavesNoPartialZip()
    {
        using var fixture = new TempDirectoryFixture();
        var engine = CreateEngine();
        var (game, settings, saveDir, backupRoot) = CreateBasicSetup(fixture);

        var payload = new byte[256 * 1024];
        new Random(123).NextBytes(payload);
        await File.WriteAllBytesAsync(Path.Combine(saveDir, "big1.bin"), payload);
        await File.WriteAllBytesAsync(Path.Combine(saveDir, "big2.bin"), payload);

        using var cts = new CancellationTokenSource();
        var progress = new InlineProgress<TransferProgress>(_ => cts.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => engine.CreateBackupAsync(game, "Default", settings, progress: progress, ct: cts.Token));

        var profileDir = Path.Combine(backupRoot, "Cyberpunk 2077", "Default");
        Assert.Empty(Directory.EnumerateFiles(profileDir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CreateBackupAsync_SameSecondCollision_AssignsSuffixAndOrdersNewestFirst()
    {
        using var fixture = new TempDirectoryFixture();
        var fixedNow = new DateTimeOffset(2026, 11, 30, 20, 15, 4, TimeSpan.FromHours(3));
        var engine = CreateEngine(() => fixedNow);
        var (game, settings, saveDir, _) = CreateBasicSetup(fixture);

        await File.WriteAllTextAsync(Path.Combine(saveDir, "slot.sav"), "v1");
        var first = await engine.CreateBackupAsync(game, "Default", settings);

        await File.WriteAllTextAsync(Path.Combine(saveDir, "slot.sav"), "v2");
        var second = await engine.CreateBackupAsync(game, "Default", settings);

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);

        var expectedStem = fixedNow.ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        Assert.Equal(expectedStem, first.Snapshot!.Metadata.SnapshotId);
        Assert.Equal(expectedStem + "_2", second.Snapshot!.Metadata.SnapshotId);
        Assert.True(File.Exists(first.Snapshot.ArchivePath));
        Assert.True(File.Exists(second.Snapshot.ArchivePath));

        var listed = await engine.ListSnapshotsAsync(game, "Default", settings);
        Assert.Equal(2, listed.Count);
        Assert.Equal(expectedStem + "_2", listed[0].Metadata.SnapshotId);
        Assert.Equal(expectedStem, listed[1].Metadata.SnapshotId);
    }

    [Fact]
    public async Task PrecheckBackupAsync_DetectsDuplicatesAndChangesCorrectly()
    {
        using var fixture = new TempDirectoryFixture();
        var engine = CreateEngine();
        var (game, settings, saveDir, _) = CreateBasicSetup(fixture);

        var savPath = Path.Combine(saveDir, "slot.sav");
        await File.WriteAllTextAsync(savPath, "state-1");

        var initialPrecheck = await engine.PrecheckBackupAsync(game, "Default", settings);
        Assert.Equal(BackupPrecheckStatus.Ready, initialPrecheck.Status);
        Assert.Null(initialPrecheck.LatestSnapshot);

        var backup = await engine.CreateBackupAsync(game, "Default", settings);
        Assert.True(backup.Succeeded);

        var dupPrecheck = await engine.PrecheckBackupAsync(game, "Default", settings);
        Assert.Equal(BackupPrecheckStatus.DuplicateDetected, dupPrecheck.Status);
        Assert.NotNull(dupPrecheck.LatestSnapshot);
        Assert.Equal(backup.Snapshot!.Metadata.ContentHash, dupPrecheck.LiveContentHash);

        await File.WriteAllTextAsync(savPath, "state-2");
        var changedPrecheck = await engine.PrecheckBackupAsync(game, "Default", settings);
        Assert.Equal(BackupPrecheckStatus.Ready, changedPrecheck.Status);
    }

    [Fact]
    public async Task RestoreSnapshotAsync_CleanReplacesOrphansAndCreatesPreRestoreSnapshot()
    {
        using var fixture = new TempDirectoryFixture();
        var t0 = new DateTimeOffset(2026, 11, 30, 18, 0, 0, TimeSpan.FromHours(3));
        var t1 = t0.AddMinutes(5);
        var currentTime = t0;
        var engine = CreateEngine(() => currentTime);
        var (game, settings, saveDir, _) = CreateBasicSetup(fixture);

        var mainSave = Path.Combine(saveDir, "main.sav");
        await File.WriteAllTextAsync(mainSave, "state-A");
        var stateATime = new DateTime(2026, 2, 1, 10, 20, 30, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(mainSave, stateATime);

        var backupA = await engine.CreateBackupAsync(game, "Default", settings, note: "State A");
        Assert.True(backupA.Succeeded);

        // Mutate live state + add orphan file and orphan directory
        await File.WriteAllTextAsync(mainSave, "mutated-state-B");
        var orphanFile = Path.Combine(saveDir, "orphan.sav");
        var orphanSubFile = Path.Combine(saveDir, "orphan_dir", "x.sav");
        Directory.CreateDirectory(Path.GetDirectoryName(orphanSubFile)!);
        await File.WriteAllTextAsync(orphanFile, "orphan");
        await File.WriteAllTextAsync(orphanSubFile, "nested-orphan");

        currentTime = t1;
        var restore = await engine.RestoreSnapshotAsync(game, backupA.Snapshot!, settings);

        Assert.True(restore.Succeeded);
        Assert.Null(restore.ErrorMessage);
        Assert.NotNull(restore.PreRestoreSnapshot);
        Assert.True(restore.PreRestoreSnapshot.Metadata.IsPreRestore);
        Assert.Contains("_pre-restore.zip", restore.PreRestoreSnapshot.ArchivePath);

        Assert.Equal("state-A", await File.ReadAllTextAsync(mainSave));
        Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(mainSave) - stateATime).TotalSeconds), 0, 2.0);
        Assert.False(File.Exists(orphanFile));
        Assert.False(Directory.Exists(Path.Combine(saveDir, "orphan_dir")));

        // Verify the pre-restore snapshot actually captured mutated-state-B + orphan
        using var preArchive = ZipFile.OpenRead(restore.PreRestoreSnapshot.ArchivePath);
        Assert.NotNull(preArchive.GetEntry("slots/0/orphan.sav"));
        Assert.NotNull(preArchive.GetEntry("slots/0/orphan_dir/x.sav"));
        using var reader = new StreamReader(preArchive.GetEntry("slots/0/main.sav")!.Open());
        Assert.Equal("mutated-state-B", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task RestoreSnapshotAsync_WhenLiveFolderMissingOrEmpty_SkipsPreRestoreSnapshot()
    {
        using var fixture = new TempDirectoryFixture();
        var engine = CreateEngine();
        var (game, settings, saveDir, _) = CreateBasicSetup(fixture);

        var mainSave = Path.Combine(saveDir, "main.sav");
        await File.WriteAllTextAsync(mainSave, "state-A");
        var backupA = await engine.CreateBackupAsync(game, "Default", settings);
        Assert.True(backupA.Succeeded);

        Directory.Delete(saveDir, recursive: true);
        Assert.False(Directory.Exists(saveDir));

        var restore = await engine.RestoreSnapshotAsync(game, backupA.Snapshot!, settings);

        Assert.True(restore.Succeeded);
        Assert.Null(restore.PreRestoreSnapshot);
        Assert.Equal("state-A", await File.ReadAllTextAsync(mainSave));

        var snapshots = await engine.ListSnapshotsAsync(game, "Default", settings);
        Assert.Single(snapshots);
        Assert.DoesNotContain(snapshots, s => s.Metadata.IsPreRestore);
    }

    [Fact]
    public async Task MultiSlotBackupAndRestore_HandlesBothSlotsIndependently()
    {
        using var fixture = new TempDirectoryFixture();
        var engine = CreateEngine();
        var slot0 = fixture.CreateSubDirectory("Slot0");
        var slot1 = fixture.CreateSubDirectory("Slot1");
        var backupRoot = fixture.CreateSubDirectory("Backups");

        var game = new GameEntry
        {
            Id = "terraria",
            Name = "Terraria",
            SavePaths = [slot0, slot1],
            ProcessNames = ["Terraria"]
        };
        var settings = new AppSettings { BackupRootPath = backupRoot };

        await File.WriteAllTextAsync(Path.Combine(slot0, "player.plr"), "player-1");
        await File.WriteAllTextAsync(Path.Combine(slot1, "world.wld"), "world-1");

        var backup = await engine.CreateBackupAsync(game, "Default", settings);
        Assert.True(backup.Succeeded);
        Assert.Equal(2, backup.Snapshot!.Metadata.Slots.Count);

        await File.WriteAllTextAsync(Path.Combine(slot0, "player.plr"), "player-2");
        await File.WriteAllTextAsync(Path.Combine(slot0, "extra0.txt"), "extra");
        await File.WriteAllTextAsync(Path.Combine(slot1, "world.wld"), "world-2");
        await File.WriteAllTextAsync(Path.Combine(slot1, "extra1.txt"), "extra");

        var restore = await engine.RestoreSnapshotAsync(game, backup.Snapshot, settings);
        Assert.True(restore.Succeeded);
        Assert.Equal("player-1", await File.ReadAllTextAsync(Path.Combine(slot0, "player.plr")));
        Assert.Equal("world-1", await File.ReadAllTextAsync(Path.Combine(slot1, "world.wld")));
        Assert.False(File.Exists(Path.Combine(slot0, "extra0.txt")));
        Assert.False(File.Exists(Path.Combine(slot1, "extra1.txt")));
    }

    [Fact]
    public async Task ZipSlipRejection_BlocksBothLiveAndSandboxRestoresWithoutMutations()
    {
        using var fixture = new TempDirectoryFixture();
        var engine = CreateEngine();
        var (game, settings, saveDir, backupRoot) = CreateBasicSetup(fixture);

        var liveFile = Path.Combine(saveDir, "safe.sav");
        await File.WriteAllTextAsync(liveFile, "untouched-live");

        var maliciousZip = Path.Combine(backupRoot, "malicious.zip");
        var metadata = new SnapshotMetadata
        {
            SnapshotId = "malicious-1",
            GameId = game.Id,
            GameName = game.Name,
            ProfileName = "Default",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ContentHash = "0000",
            FileCount = 1,
            UncompressedBytes = 4,
            Slots = [new SnapshotSlotMapping(0, saveDir)]
        };

        using (var archive = ZipFile.Open(maliciousZip, ZipArchiveMode.Create))
        {
            var metaEntry = archive.CreateEntry(ZipBackupEngine.MetadataEntryName);
            await using (var ms = metaEntry.Open())
            {
                await JsonSerializer.SerializeAsync(ms, metadata, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });
            }

            var evilEntry = archive.CreateEntry("slots/0/../../evil.txt");
            await using (var es = evilEntry.Open())
            await using (var writer = new StreamWriter(es))
            {
                await writer.WriteAsync("pwn");
            }
        }

        var snapshot = new SnapshotInfo(metadata, maliciousZip, new FileInfo(maliciousZip).Length);
        var sandboxRoot = fixture.CreateSubDirectory("Sandbox");

        var liveRestore = await engine.RestoreSnapshotAsync(game, snapshot, settings);
        var sandboxRestore = await engine.RestoreToSandboxAsync(game, snapshot, sandboxRoot);

        Assert.False(liveRestore.Succeeded);
        Assert.False(sandboxRestore.Succeeded);
        Assert.Equal("untouched-live", await File.ReadAllTextAsync(liveFile));
        Assert.False(File.Exists(Path.Combine(fixture.RootPath, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(fixture.RootPath, "LiveSaves", "evil.txt")));
    }

    [Fact]
    public async Task RestoreToSandboxAsync_ExtractsToSandboxWithoutTouchingLiveOrCreatingPreRestore()
    {
        using var fixture = new TempDirectoryFixture();
        var engine = CreateEngine();
        var (game, settings, saveDir, _) = CreateBasicSetup(fixture);

        var liveFile = Path.Combine(saveDir, "save.dat");
        await File.WriteAllTextAsync(liveFile, "snapshot-content");
        var expectedTime = new DateTime(2025, 8, 15, 9, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(liveFile, expectedTime);

        var backup = await engine.CreateBackupAsync(game, "Default", settings);
        Assert.True(backup.Succeeded);

        await File.WriteAllTextAsync(liveFile, "modified-live-content");

        var sandboxRoot = fixture.CreateSubDirectory("Sandbox");
        var result = await engine.RestoreToSandboxAsync(game, backup.Snapshot!, sandboxRoot);

        Assert.True(result.Succeeded);
        Assert.Null(result.PreRestoreSnapshot);
        Assert.NotNull(result.RestoredOutputPath);

        var expectedSandboxDir = Path.Combine(sandboxRoot, "Cyberpunk 2077");
        var expectedSandboxFile = Path.Combine(expectedSandboxDir, "save.dat");

        Assert.Equal(expectedSandboxDir, result.RestoredOutputPath);
        Assert.True(File.Exists(expectedSandboxFile));
        Assert.Equal("snapshot-content", await File.ReadAllTextAsync(expectedSandboxFile));
        Assert.InRange(Math.Abs((File.GetLastWriteTimeUtc(expectedSandboxFile) - expectedTime).TotalSeconds), 0, 2.0);
        Assert.Equal("modified-live-content", await File.ReadAllTextAsync(liveFile));

        var snapshots = await engine.ListSnapshotsAsync(game, "Default", settings);
        Assert.Single(snapshots);
    }

    [Fact]
    public async Task RestoreToSandboxAsync_MultiSlot_UsesLeafNamesAndDisambiguatesCollisions()
    {
        using var fixture = new TempDirectoryFixture();
        var engine = CreateEngine();
        var backupRoot = fixture.CreateSubDirectory("Backups");

        // Distinct leaf names
        var playersDir = fixture.CreateSubDirectory("TerrariaLive", "Players");
        var worldsDir = fixture.CreateSubDirectory("TerrariaLive", "Worlds");
        await File.WriteAllTextAsync(Path.Combine(playersDir, "hero.plr"), "hero");
        await File.WriteAllTextAsync(Path.Combine(worldsDir, "world.wld"), "world");

        var distinctGame = new GameEntry
        {
            Id = "terraria",
            Name = "Terraria",
            SavePaths = [playersDir, worldsDir]
        };
        var settings = new AppSettings { BackupRootPath = backupRoot };
        var distinctBackup = await engine.CreateBackupAsync(distinctGame, "Default", settings);
        Assert.True(distinctBackup.Succeeded);

        var sandboxRoot = fixture.CreateSubDirectory("Sandbox");
        var distinctResult = await engine.RestoreToSandboxAsync(distinctGame, distinctBackup.Snapshot!, sandboxRoot);

        Assert.True(distinctResult.Succeeded);
        Assert.Equal(Path.Combine(sandboxRoot, "Terraria"), distinctResult.RestoredOutputPath);
        Assert.Equal("hero", await File.ReadAllTextAsync(Path.Combine(sandboxRoot, "Terraria", "Players", "hero.plr")));
        Assert.Equal("world", await File.ReadAllTextAsync(Path.Combine(sandboxRoot, "Terraria", "Worlds", "world.wld")));

        // Colliding leaf names
        var steamSaves = fixture.CreateSubDirectory("SlotA", "Saves");
        var gogSaves = fixture.CreateSubDirectory("SlotB", "Saves");
        await File.WriteAllTextAsync(Path.Combine(steamSaves, "a.sav"), "from-a");
        await File.WriteAllTextAsync(Path.Combine(gogSaves, "b.sav"), "from-b");

        var collidingGame = new GameEntry
        {
            Id = "skyrim",
            Name = "Skyrim",
            SavePaths = [steamSaves, gogSaves]
        };
        var collidingBackup = await engine.CreateBackupAsync(collidingGame, "Default", settings);
        Assert.True(collidingBackup.Succeeded);

        var collidingResult = await engine.RestoreToSandboxAsync(collidingGame, collidingBackup.Snapshot!, sandboxRoot);

        Assert.True(collidingResult.Succeeded);
        Assert.Equal("from-a", await File.ReadAllTextAsync(Path.Combine(sandboxRoot, "Skyrim", "Saves", "a.sav")));
        Assert.Equal("from-b", await File.ReadAllTextAsync(Path.Combine(sandboxRoot, "Skyrim", "Saves_slot1", "b.sav")));
    }

    [Fact]
    public async Task UpdateSnapshotNoteAndDeleteSnapshot_WorkAtomically()
    {
        using var fixture = new TempDirectoryFixture();
        var engine = CreateEngine();
        var (game, settings, saveDir, _) = CreateBasicSetup(fixture);

        await File.WriteAllTextAsync(Path.Combine(saveDir, "save.dat"), "data");
        var backup = await engine.CreateBackupAsync(game, "Default", settings, note: "Initial");
        Assert.True(backup.Succeeded);

        var updated = await engine.UpdateSnapshotNoteAsync(backup.Snapshot!, "Updated note");
        Assert.Equal("Updated note", updated.Metadata.Note);
        Assert.False(File.Exists(updated.ArchivePath + ".tmp"));

        var listed = await engine.ListSnapshotsAsync(game, "Default", settings);
        Assert.Single(listed);
        Assert.Equal("Updated note", listed[0].Metadata.Note);

        using (var archive = ZipFile.OpenRead(updated.ArchivePath))
        {
            Assert.NotNull(archive.GetEntry("slots/0/save.dat"));
        }

        await engine.DeleteSnapshotAsync(updated);
        Assert.False(File.Exists(updated.ArchivePath));
        Assert.Empty(await engine.ListSnapshotsAsync(game, "Default", settings));
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
