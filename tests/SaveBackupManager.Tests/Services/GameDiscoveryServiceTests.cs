using System.Text.Json;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Services;
using SaveBackupManager.Core.Storage;
using SaveBackupManager.Tests.Helpers;

namespace SaveBackupManager.Tests.Services;

public sealed class GameDiscoveryServiceTests
{
    private static void WriteManifest(TempDirectoryFixture fixture, params ManifestEntry[] entries)
    {
        var manifest = new ManifestFile
        {
            SchemaVersion = 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            Games = entries.ToList()
        };

        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        });
        fixture.CreateFile("manifest.json", json);
    }

    private static PathResolver CreateResolver(TempDirectoryFixture fixture) =>
        new(new PathResolverEnvironment
        {
            SavedGames = fixture.CreateSubDirectory("SavedGames"),
            Documents = fixture.CreateSubDirectory("Documents"),
            AppData = fixture.CreateSubDirectory("AppData")
        });

    [Fact]
    public async Task DiscoverAndMergeAsync_AddsOnlyGamesWithExistingPathsOnDisk()
    {
        using var fixture = new TempDirectoryFixture();
        var resolver = CreateResolver(fixture);
        fixture.CreateSubDirectory("SavedGames", "GameA");

        WriteManifest(
            fixture,
            new ManifestEntry
            {
                Id = "game-a",
                Name = "Game A",
                SavePathTemplates = ["<winSavedGames>/GameA"],
                ProcessNames = ["GameA"]
            },
            new ManifestEntry
            {
                Id = "game-b",
                Name = "Game B",
                SavePathTemplates = ["<winSavedGames>/GameB"],
                ProcessNames = ["GameB"]
            });

        using var repo = new ManifestRepository(fixture.RootPath);
        var discovery = new GameDiscoveryService(repo, resolver);
        var settings = new AppSettings { BackupRootPath = fixture.CreateSubDirectory("Backups") };

        var result = await discovery.DiscoverAndMergeAsync([], settings);

        Assert.Single(result);
        Assert.Equal("game-a", result[0].Id);
        Assert.Equal("Default", result[0].ActiveProfile);
        Assert.Equal(["Default"], result[0].Profiles);
        Assert.False(result[0].IsCustomGame);
        Assert.False(result[0].IsUserCustomized);
    }

    [Fact]
    public async Task DiscoverAndMergeAsync_ProtectsUserCustomizedAndCustomGamesFromOverwriteOrPruning()
    {
        using var fixture = new TempDirectoryFixture();
        var resolver = CreateResolver(fixture);

        WriteManifest(
            fixture,
            new ManifestEntry
            {
                Id = "cyberpunk-2077",
                Name = "Cyberpunk 2077 Updated",
                SavePathTemplates = ["<winSavedGames>/NewManifestPath"],
                ProcessNames = ["NewProc"]
            });

        var customizedGame = new GameEntry
        {
            Id = "cyberpunk-2077",
            Name = "Cyberpunk 2077",
            SavePaths = [Path.Combine(fixture.RootPath, "UserOverridePath")],
            ProcessNames = ["UserProc"],
            ActiveProfile = "Modded",
            Profiles = ["Default", "Modded"],
            IsCustomGame = false,
            IsUserCustomized = true
        };

        var customGame = new GameEntry
        {
            Id = "my-indie-game",
            Name = "My Indie Game",
            SavePaths = [Path.Combine(fixture.RootPath, "CustomMissingPath")],
            ProcessNames = ["Indie"],
            IsCustomGame = true,
            IsUserCustomized = false
        };

        using var repo = new ManifestRepository(fixture.RootPath);
        var discovery = new GameDiscoveryService(repo, resolver);
        var settings = new AppSettings { BackupRootPath = fixture.CreateSubDirectory("Backups") };

        var result = await discovery.DiscoverAndMergeAsync([customizedGame, customGame], settings);

        Assert.Equal(2, result.Count);

        var restoredCustomized = result.Single(g => g.Id == "cyberpunk-2077");
        Assert.Equal([Path.Combine(fixture.RootPath, "UserOverridePath")], restoredCustomized.SavePaths);
        Assert.Equal(["UserProc"], restoredCustomized.ProcessNames);
        Assert.Equal("Modded", restoredCustomized.ActiveProfile);

        var restoredCustom = result.Single(g => g.Id == "my-indie-game");
        Assert.Equal([Path.Combine(fixture.RootPath, "CustomMissingPath")], restoredCustom.SavePaths);
    }

    [Fact]
    public async Task DiscoverAndMergeAsync_AppliesFourCasePruningRuleCorrectly()
    {
        using var fixture = new TempDirectoryFixture();
        var resolver = CreateResolver(fixture);
        var backupRoot = fixture.CreateSubDirectory("Backups");

        // Case 1: Live save exists, no backups -> kept & refreshed from manifest
        var liveOnlyDir = fixture.CreateSubDirectory("SavedGames", "LiveOnly");
        // Case 2: No live save, backups exist -> kept & preserves SavePaths and Profiles
        var backupsOnlyName = "Backups Only";
        fixture.CreateFile(Path.Combine("Backups", PathSanitizer.SanitizeSegment(backupsOnlyName), "Modded", "2026-11-30_20-00-00.zip"), "zip");
        // Case 3: Live save exists, backups exist -> kept
        var bothDir = fixture.CreateSubDirectory("SavedGames", "BothGame");
        fixture.CreateFile(Path.Combine("Backups", "Both Game", "Default", "2026-11-30_20-00-00.zip"), "zip");
        // Case 4: Neither live save nor backups exist -> pruned

        WriteManifest(
            fixture,
            new ManifestEntry
            {
                Id = "live-only",
                Name = "Live Only Refreshed",
                SavePathTemplates = ["<winSavedGames>/LiveOnly"],
                ProcessNames = ["LiveOnlyNew"]
            },
            new ManifestEntry
            {
                Id = "backups-only",
                Name = backupsOnlyName,
                SavePathTemplates = ["<winSavedGames>/MissingBackupsOnly"],
                ProcessNames = ["BackupsOnly"]
            },
            new ManifestEntry
            {
                Id = "both-game",
                Name = "Both Game",
                SavePathTemplates = ["<winSavedGames>/BothGame"],
                ProcessNames = ["BothGame"]
            },
            new ManifestEntry
            {
                Id = "neither-game",
                Name = "Neither Game",
                SavePathTemplates = ["<winSavedGames>/MissingNeither"],
                ProcessNames = ["Neither"]
            });

        var existing = new List<GameEntry>
        {
            new()
            {
                Id = "live-only",
                Name = "Live Only",
                SavePaths = [liveOnlyDir],
                ProcessNames = ["LiveOnlyOld"]
            },
            new()
            {
                Id = "backups-only",
                Name = backupsOnlyName,
                SavePaths = [Path.Combine(fixture.RootPath, "LastKnownBackupsOnly")],
                ProcessNames = ["BackupsOnly"],
                ActiveProfile = "Modded",
                Profiles = ["Default", "Modded"]
            },
            new()
            {
                Id = "both-game",
                Name = "Both Game",
                SavePaths = [bothDir],
                ProcessNames = ["BothGame"]
            },
            new()
            {
                Id = "neither-game",
                Name = "Neither Game",
                SavePaths = [Path.Combine(fixture.RootPath, "GoneDir")],
                ProcessNames = ["Neither"]
            }
        };

        using var repo = new ManifestRepository(fixture.RootPath);
        var discovery = new GameDiscoveryService(repo, resolver);
        var settings = new AppSettings { BackupRootPath = backupRoot };

        var result = await discovery.DiscoverAndMergeAsync(existing, settings);

        Assert.Equal(3, result.Count);

        var c1 = result.Single(g => g.Id == "live-only");
        Assert.Equal("Live Only Refreshed", c1.Name);
        Assert.Equal(["LiveOnlyNew"], c1.ProcessNames);

        var c2 = result.Single(g => g.Id == "backups-only");
        Assert.Equal([Path.Combine(fixture.RootPath, "LastKnownBackupsOnly")], c2.SavePaths);
        Assert.Equal("Modded", c2.ActiveProfile);
        Assert.Equal(["Default", "Modded"], c2.Profiles);

        Assert.Contains(result, g => g.Id == "both-game");
        Assert.DoesNotContain(result, g => g.Id == "neither-game");
    }
}
