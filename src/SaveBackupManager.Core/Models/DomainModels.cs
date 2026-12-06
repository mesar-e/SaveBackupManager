using System.IO.Compression;
using System.Text.Json.Serialization;

namespace SaveBackupManager.Core.Models;

public sealed record GameEntry
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public List<string> SavePaths { get; init; } = [];
    public List<string> ProcessNames { get; init; } = [];
    public string ActiveProfile { get; init; } = "Default";
    public List<string> Profiles { get; init; } = ["Default"];
    public bool IsCustomGame { get; init; }
    public bool IsUserCustomized { get; init; }
    public int? SteamAppId { get; init; }
    public string? CustomCoverPath { get; init; }
}

public sealed record GameLibraryFile
{
    public int SchemaVersion { get; init; } = 1;
    public List<GameEntry> Games { get; init; } = [];
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UiLayoutMode
{
    MasterDetail,
    CardGrid
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThemePreset
{
    EmberDark,
    ObsidianBlue,
    RoseSlate,
    EmeraldNight,
    Custom
}

public sealed record AppSettings
{
    public const string DefaultManifestUrl =
        "https://raw.githubusercontent.com/mesar-e/SaveBackupManager/main/src/SaveBackupManager.Core/Resources/manifest.json";

    public int SchemaVersion { get; init; } = 1;

    public string BackupRootPath { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "GameBackups");

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CompressionLevel CompressionLevel { get; init; } = CompressionLevel.Fastest;

    public bool CheckRunningProcesses { get; init; } = true;

    public string ManifestUrl { get; init; } = DefaultManifestUrl;

    public DateTimeOffset? LastManifestUpdatedUtc { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public UiLayoutMode LayoutMode { get; init; } = UiLayoutMode.MasterDetail;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ThemePreset ThemePreset { get; init; } = ThemePreset.EmberDark;

    public string BackgroundHex { get; init; } = "#17181E";
    public string ForegroundHex { get; init; } = "#F3F4F6";
    public string AccentHex { get; init; } = "#FF6B35";
}

public sealed record ManifestEntry
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public List<string> SavePathTemplates { get; init; } = [];
    public List<string> ProcessNames { get; init; } = [];
    public int? SteamAppId { get; init; }
}

public sealed record ManifestFile
{
    public int SchemaVersion { get; init; } = 1;
    public DateTimeOffset UpdatedAtUtc { get; init; }
    public List<ManifestEntry> Games { get; init; } = [];
}

public sealed record SnapshotSlotMapping(int Index, string OriginalPath);

public sealed record SnapshotMetadata
{
    public int SchemaVersion { get; init; } = 1;
    public string SnapshotId { get; init; } = string.Empty;
    public string GameId { get; init; } = string.Empty;
    public string GameName { get; init; } = string.Empty;
    public string ProfileName { get; init; } = "Default";
    public DateTimeOffset CreatedAtUtc { get; init; }
    public string ContentHash { get; init; } = string.Empty;
    public int FileCount { get; init; }
    public long UncompressedBytes { get; init; }
    public string? Note { get; init; }
    public bool IsPreRestore { get; init; }
    public List<SnapshotSlotMapping> Slots { get; init; } = [];
}

public sealed record SnapshotInfo(
    SnapshotMetadata Metadata,
    string ArchivePath,
    long CompressedBytes);
