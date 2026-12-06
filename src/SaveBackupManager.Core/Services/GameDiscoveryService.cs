using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.Core.Services;

public sealed class GameDiscoveryService : IGameDiscoveryService
{
    private readonly IManifestRepository _manifestRepository;
    private readonly IPathResolver _pathResolver;

    public GameDiscoveryService(IManifestRepository manifestRepository, IPathResolver pathResolver)
    {
        _manifestRepository = manifestRepository ?? throw new ArgumentNullException(nameof(manifestRepository));
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
    }

    public async Task<IReadOnlyList<GameEntry>> DiscoverAndMergeAsync(
        IReadOnlyList<GameEntry> existingGames,
        AppSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(existingGames);
        ArgumentNullException.ThrowIfNull(settings);

        var manifest = await _manifestRepository.LoadAsync(ct).ConfigureAwait(false);
        return await Task.Run(() => MergeEntries(manifest, existingGames, settings, ct), ct)
            .ConfigureAwait(false);
    }

    private IReadOnlyList<GameEntry> MergeEntries(
        ManifestFile manifest,
        IReadOnlyList<GameEntry> existingGames,
        AppSettings settings,
        CancellationToken ct)
    {
        var manifestById = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.Games)
        {
            ct.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(entry.Id))
            {
                manifestById.TryAdd(entry.Id, entry);
            }
        }

        var merged = new List<GameEntry>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var existing in existingGames)
        {
            ct.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(existing.Id))
            {
                seenIds.Add(existing.Id);
            }

            manifestById.TryGetValue(existing.Id, out var manifestEntry);

            if (existing.IsCustomGame || existing.IsUserCustomized)
            {
                var preserved = NormalizeProfiles(existing);
                if (manifestEntry is not null && preserved.SteamAppId is null && manifestEntry.SteamAppId is not null)
                {
                    preserved = preserved with { SteamAppId = manifestEntry.SteamAppId };
                }

                merged.Add(preserved);
                continue;
            }

            var manifestDiskPaths = manifestEntry is not null
                ? _pathResolver.ResolvePaths(manifestEntry.SavePathTemplates).Where(PathExistsOnDisk).ToList()
                : [];

            var existingDiskPaths = _pathResolver.ResolvePaths(existing.SavePaths).Where(PathExistsOnDisk).ToList();

            var hasLiveSaves = manifestDiskPaths.Count > 0 || existingDiskPaths.Count > 0;
            var hasBackups = HasExistingBackups(existing, settings.BackupRootPath);

            if (!hasLiveSaves && !hasBackups)
            {
                continue;
            }

            if (manifestEntry is not null)
            {
                var updated = NormalizeProfiles(existing) with
                {
                    Name = manifestEntry.Name,
                    ProcessNames = manifestEntry.ProcessNames.ToList(),
                    SavePaths = manifestDiskPaths.Count > 0
                        ? manifestDiskPaths
                        : existing.SavePaths.ToList(),
                    SteamAppId = existing.SteamAppId ?? manifestEntry.SteamAppId
                };
                merged.Add(updated);
            }
            else
            {
                merged.Add(NormalizeProfiles(existing));
            }
        }

        foreach (var manifestEntry in manifest.Games)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(manifestEntry.Id) || !seenIds.Add(manifestEntry.Id))
            {
                continue;
            }

            var diskPaths = _pathResolver.ResolvePaths(manifestEntry.SavePathTemplates)
                .Where(PathExistsOnDisk)
                .ToList();

            if (diskPaths.Count == 0)
            {
                continue;
            }

            merged.Add(new GameEntry
            {
                Id = manifestEntry.Id,
                Name = manifestEntry.Name,
                SavePaths = diskPaths,
                ProcessNames = manifestEntry.ProcessNames.ToList(),
                ActiveProfile = "Default",
                Profiles = ["Default"],
                IsCustomGame = false,
                IsUserCustomized = false,
                SteamAppId = manifestEntry.SteamAppId
            });
        }

        merged.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return merged;
    }

    private static bool PathExistsOnDisk(string path) =>
        Directory.Exists(path) || File.Exists(path);

    private static bool HasExistingBackups(GameEntry game, string backupRootPath)
    {
        if (string.IsNullOrWhiteSpace(backupRootPath))
        {
            return false;
        }

        var gameBackupDir = Path.Combine(backupRootPath, PathSanitizer.SanitizeSegment(game.Name));
        if (!Directory.Exists(gameBackupDir))
        {
            return false;
        }

        try
        {
            return Directory.EnumerateFileSystemEntries(gameBackupDir).Any();
        }
        catch
        {
            return false;
        }
    }

    private static GameEntry NormalizeProfiles(GameEntry entry)
    {
        var profiles = entry.Profiles?
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        if (!profiles.Contains("Default", StringComparer.OrdinalIgnoreCase))
        {
            profiles.Insert(0, "Default");
        }

        var active = string.IsNullOrWhiteSpace(entry.ActiveProfile)
            ? "Default"
            : entry.ActiveProfile.Trim();

        if (!profiles.Contains(active, StringComparer.OrdinalIgnoreCase))
        {
            profiles.Add(active);
        }

        return entry with
        {
            ActiveProfile = active,
            Profiles = profiles
        };
    }
}
