using System.IO.Compression;
using System.Text.Json;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.Tests.Models;

public sealed class DomainModelTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    [Fact]
    public void GameEntry_DefaultsToDefaultProfile()
    {
        var game = new GameEntry { Id = "elden-ring", Name = "Elden Ring" };

        Assert.Equal("Default", game.ActiveProfile);
        Assert.Single(game.Profiles);
        Assert.Equal("Default", game.Profiles[0]);
        Assert.False(game.IsCustomGame);
        Assert.False(game.IsUserCustomized);
    }

    [Fact]
    public void AppSettings_HasExpectedDefaults()
    {
        var settings = new AppSettings();
        var expectedBackupRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "GameBackups");

        Assert.Equal(1, settings.SchemaVersion);
        Assert.Equal(CompressionLevel.Fastest, settings.CompressionLevel);
        Assert.Equal(expectedBackupRoot, settings.BackupRootPath);
        Assert.True(settings.CheckRunningProcesses);
        Assert.Equal(AppSettings.DefaultManifestUrl, settings.ManifestUrl);
        Assert.Null(settings.LastManifestUpdatedUtc);
        Assert.Equal(UiLayoutMode.MasterDetail, settings.LayoutMode);
        Assert.Equal(ThemePreset.EmberDark, settings.ThemePreset);
        Assert.Equal("#17181E", settings.BackgroundHex);
        Assert.Equal("#F3F4F6", settings.ForegroundHex);
        Assert.Equal("#FF6B35", settings.AccentHex);
    }

    [Fact]
    public void AppSettings_RoundTripsThemePresetAndCustomColors()
    {
        var original = new AppSettings
        {
            ThemePreset = ThemePreset.Custom,
            BackgroundHex = "#101218",
            ForegroundHex = "#EAECEF",
            AccentHex = "#10B981"
        };

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);

        Assert.NotNull(restored);
        Assert.Contains("\"Custom\"", json);
        Assert.Equal(ThemePreset.Custom, restored.ThemePreset);
        Assert.Equal("#101218", restored.BackgroundHex);
        Assert.Equal("#EAECEF", restored.ForegroundHex);
        Assert.Equal("#10B981", restored.AccentHex);
    }

    [Fact]
    public void AppSettings_RoundTripsLayoutModeCardGrid()
    {
        var original = new AppSettings { LayoutMode = UiLayoutMode.CardGrid };
        var json = JsonSerializer.Serialize(original, JsonOptions);
        var restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);

        Assert.NotNull(restored);
        Assert.Contains("\"CardGrid\"", json);
        Assert.Equal(UiLayoutMode.CardGrid, restored.LayoutMode);
    }

    [Fact]
    public void GameEntry_RoundTripsWithSystemTextJson()
    {
        var original = new GameEntry
        {
            Id = "cyberpunk-2077",
            Name = "Cyberpunk 2077",
            SavePaths = [@"%USERPROFILE%\Saved Games\CD Projekt Red\Cyberpunk 2077"],
            ProcessNames = ["Cyberpunk2077"],
            ActiveProfile = "Modded",
            Profiles = ["Default", "Modded"],
            IsCustomGame = false,
            IsUserCustomized = true
        };

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var restored = JsonSerializer.Deserialize<GameEntry>(json, JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(original.Id, restored.Id);
        Assert.Equal(original.Name, restored.Name);
        Assert.Equal(original.SavePaths, restored.SavePaths);
        Assert.Equal(original.ProcessNames, restored.ProcessNames);
        Assert.Equal(original.ActiveProfile, restored.ActiveProfile);
        Assert.Equal(original.Profiles, restored.Profiles);
        Assert.Equal(original.IsCustomGame, restored.IsCustomGame);
        Assert.Equal(original.IsUserCustomized, restored.IsUserCustomized);
    }

    [Fact]
    public void SnapshotMetadata_RoundTripsWithSystemTextJson()
    {
        var created = new DateTimeOffset(2026, 11, 30, 17, 15, 4, TimeSpan.Zero);
        var original = new SnapshotMetadata
        {
            SchemaVersion = 1,
            SnapshotId = "2026-11-30_20-15-04",
            GameId = "cyberpunk-2077",
            GameName = "Cyberpunk 2077",
            ProfileName = "Default",
            CreatedAtUtc = created,
            ContentHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            FileCount = 42,
            UncompressedBytes = 18_432_000,
            Note = "Before Phantom Liberty finale",
            IsPreRestore = false,
            Slots =
            [
                new SnapshotSlotMapping(0, @"%USERPROFILE%\Saved Games\CD Projekt Red\Cyberpunk 2077")
            ]
        };

        var json = JsonSerializer.Serialize(original, JsonOptions);
        var restored = JsonSerializer.Deserialize<SnapshotMetadata>(json, JsonOptions);

        Assert.NotNull(restored);
        Assert.Equal(original.SnapshotId, restored.SnapshotId);
        Assert.Equal(original.GameId, restored.GameId);
        Assert.Equal(original.GameName, restored.GameName);
        Assert.Equal(original.ProfileName, restored.ProfileName);
        Assert.Equal(original.CreatedAtUtc, restored.CreatedAtUtc);
        Assert.Equal(original.ContentHash, restored.ContentHash);
        Assert.Equal(original.FileCount, restored.FileCount);
        Assert.Equal(original.UncompressedBytes, restored.UncompressedBytes);
        Assert.Equal(original.Note, restored.Note);
        Assert.Equal(original.IsPreRestore, restored.IsPreRestore);
        Assert.Equal(original.Slots, restored.Slots);
    }
}
