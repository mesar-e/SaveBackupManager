using System.Collections.Concurrent;
using System.Text.Json;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Storage;

namespace SaveBackupManager.Core.Services;

public sealed class CoverArtService : ICoverArtService, IDisposable
{
    private readonly string _cacheDirectory;
    private readonly IReadOnlyList<string> _steamLibraryCacheRoots;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    private readonly ConcurrentDictionary<string, byte> _sessionMisses = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _cacheLocks = new(StringComparer.OrdinalIgnoreCase);

    public CoverArtService()
        : this(
            Path.Combine(AtomicJsonStorage.GetDefaultAppDataDirectory(), "cache", "covers"),
            PathResolverEnvironment.DiscoverExistingSteamSubdirectories("appcache", "librarycache"),
            null)
    {
    }

    public CoverArtService(
        string cacheDirectory,
        IReadOnlyList<string>? steamLibraryCacheRoots = null,
        HttpClient? httpClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _cacheDirectory = cacheDirectory;
        _steamLibraryCacheRoots = steamLibraryCacheRoots ?? [];

        if (httpClient is null)
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
    }

    public async Task<string?> ResolveCoverImagePathAsync(GameEntry game, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(game);

        // 1. User-selected custom cover takes top precedence.
        if (!string.IsNullOrWhiteSpace(game.CustomCoverPath) && File.Exists(game.CustomCoverPath))
        {
            return game.CustomCoverPath;
        }

        // 2. Local cover cache (<cacheDirectory>/<SanitizedId>.jpg).
        var sanitizedId = PathSanitizer.SanitizeSegment(game.Id, PathSanitizer.CreateSlug(game.Name));
        var cachePath = Path.Combine(_cacheDirectory, sanitizedId + ".jpg");
        if (HasNonEmptyFile(cachePath))
        {
            return cachePath;
        }

        // 3. Local Steam appcache/librarycache when SteamAppId is known.
        if (game.SteamAppId is int localAppId && localAppId > 0)
        {
            var localSteamCover = TryFindLocalSteamCover(localAppId);
            if (localSteamCover is not null)
            {
                return localSteamCover;
            }
        }

        // 4. Session miss short-circuit so offline launches don't retry repeatedly.
        var missKey = $"{sanitizedId}:{game.SteamAppId?.ToString() ?? game.Name}";
        if (_sessionMisses.ContainsKey(missKey))
        {
            return null;
        }

        var pathLock = _cacheLocks.GetOrAdd(cachePath, _ => new SemaphoreSlim(1, 1));
        await pathLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (HasNonEmptyFile(cachePath))
            {
                return cachePath;
            }

            if (_sessionMisses.ContainsKey(missKey))
            {
                return null;
            }

            var resolvedAppId = game.SteamAppId;
            if ((resolvedAppId is null || resolvedAppId <= 0) && !string.IsNullOrWhiteSpace(game.Name))
            {
                resolvedAppId = await TrySearchSteamAppIdAsync(game.Name, ct).ConfigureAwait(false);
            }

            if (resolvedAppId is int targetAppId && targetAppId > 0)
            {
                if (await TryDownloadSteamCoverAsync(targetAppId, cachePath, ct).ConfigureAwait(false))
                {
                    return cachePath;
                }
            }

            _sessionMisses.TryAdd(missKey, 0);
            return null;
        }
        finally
        {
            pathLock.Release();
        }
    }

    private string? TryFindLocalSteamCover(int appId)
    {
        string[] candidateFileNames =
        [
            $"{appId}_header.jpg",
            $"{appId}_library_hero.jpg",
            $"{appId}_library_600x900.jpg"
        ];

        foreach (var root in _steamLibraryCacheRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            foreach (var fileName in candidateFileNames)
            {
                var candidate = Path.Combine(root, fileName);
                if (HasNonEmptyFile(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private async Task<int?> TrySearchSteamAppIdAsync(string gameName, CancellationToken ct)
    {
        try
        {
            var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(gameName.Trim())}&l=english&cc=US";
            using var response = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            if (doc.RootElement.TryGetProperty("items", out var items) &&
                items.ValueKind == JsonValueKind.Array &&
                items.GetArrayLength() > 0 &&
                items[0].TryGetProperty("id", out var idElement) &&
                idElement.TryGetInt32(out var appId) &&
                appId > 0)
            {
                return appId;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Ignore store search errors cleanly.
        }

        return null;
    }

    private async Task<bool> TryDownloadSteamCoverAsync(int appId, string cachePath, CancellationToken ct)
    {
        string[] urls =
        [
            $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg",
            $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900_2x.jpg"
        ];

        foreach (var url in urls)
        {
            var tmpPath = cachePath + ".tmp";
            try
            {
                using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                if (bytes.Length == 0)
                {
                    continue;
                }

                Directory.CreateDirectory(_cacheDirectory);
                await File.WriteAllBytesAsync(tmpPath, bytes, ct).ConfigureAwait(false);
                File.Move(tmpPath, cachePath, overwrite: true);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                TryDeleteFile(tmpPath);
                throw;
            }
            catch
            {
                TryDeleteFile(tmpPath);
            }
        }

        return false;
    }

    private static bool HasNonEmptyFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            return new FileInfo(path).Length > 0;
        }
        catch
        {
            return false;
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
            // Ignore cleanup errors.
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
