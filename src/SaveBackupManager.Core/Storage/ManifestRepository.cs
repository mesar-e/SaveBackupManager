using System.IO.Compression;
using System.Text.Json;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Services;
using YamlDotNet.Core;

namespace SaveBackupManager.Core.Storage;

public sealed class ManifestRepository : IManifestRepository, IDisposable
{
    private const string EmbeddedResourceName = "SaveBackupManager.Core.Resources.manifest.json.gz";

    private readonly string _cachedManifestPath;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public ManifestRepository(HttpClient? httpClient = null)
        : this(AtomicJsonStorage.GetDefaultAppDataDirectory(), httpClient)
    {
    }

    public ManifestRepository(string appDataDirectory, HttpClient? httpClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDataDirectory);
        _cachedManifestPath = Path.Combine(appDataDirectory, "manifest.json");

        if (httpClient is null)
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
    }

    public async Task<ManifestFile> LoadAsync(CancellationToken ct = default)
    {
        if (File.Exists(_cachedManifestPath))
        {
            try
            {
                var cached = await AtomicJsonStorage.ReadAsync<ManifestFile>(_cachedManifestPath, ct)
                    .ConfigureAwait(false);
                if (cached is not null && cached.Games.Count > 0)
                {
                    return cached;
                }
            }
            catch (JsonException)
            {
                // Fall back silently to embedded manifest.
            }
        }

        await using var stream = typeof(ManifestRepository).Assembly
            .GetManifestResourceStream(EmbeddedResourceName);

        if (stream is null)
        {
            throw new InvalidOperationException(
                $"Embedded manifest resource '{EmbeddedResourceName}' could not be found.");
        }

        await using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        var embedded = await JsonSerializer.DeserializeAsync<ManifestFile>(
            gzip,
            AtomicJsonStorage.DefaultOptions,
            ct).ConfigureAwait(false);

        return embedded ?? throw new InvalidOperationException("Embedded manifest deserialized to null.");
    }

    public async Task<ManifestUpdateResult> UpdateFromRemoteAsync(
        AppSettings settings,
        ISettingsStore settingsStore,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(settingsStore);

        if (!Uri.TryCreate(settings.ManifestUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new ManifestUpdateResult(false, 0, null, "Manifest URL must be an absolute HTTP or HTTPS URL.");
        }

        try
        {
            await using var responseStream = await _httpClient.GetStreamAsync(uri, ct).ConfigureAwait(false);

            ManifestFile? manifest;
            if (uri.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                manifest = await JsonSerializer.DeserializeAsync<ManifestFile>(
                    responseStream,
                    AtomicJsonStorage.DefaultOptions,
                    ct).ConfigureAwait(false);
            }
            else
            {
                using var reader = new StreamReader(responseStream);
                manifest = LudusaviManifestConverter.ConvertFromYaml(reader);
            }

            if (manifest is null || manifest.SchemaVersion < 1 || manifest.Games.Count == 0)
            {
                return new ManifestUpdateResult(false, 0, null, "Downloaded manifest is empty or has an invalid schema.");
            }

            await AtomicJsonStorage.WriteAtomicAsync(_cachedManifestPath, manifest, ct).ConfigureAwait(false);

            var now = DateTimeOffset.UtcNow;
            await settingsStore.SaveAsync(settings with { LastManifestUpdatedUtc = now }, ct).ConfigureAwait(false);

            return new ManifestUpdateResult(true, manifest.Games.Count, now, null);
        }
        catch (HttpRequestException ex)
        {
            return new ManifestUpdateResult(false, 0, null, ex.Message);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new ManifestUpdateResult(false, 0, null, ex.Message);
        }
        catch (JsonException ex)
        {
            return new ManifestUpdateResult(false, 0, null, ex.Message);
        }
        catch (YamlException ex)
        {
            return new ManifestUpdateResult(false, 0, null, ex.Message);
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
