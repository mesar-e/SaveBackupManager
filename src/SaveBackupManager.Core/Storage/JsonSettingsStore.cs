using System.Text.Json;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.Core.Storage;

public sealed class JsonSettingsStore : ISettingsStore, IDisposable
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public JsonSettingsStore()
        : this(AtomicJsonStorage.GetDefaultAppDataDirectory())
    {
    }

    public JsonSettingsStore(string appDataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDataDirectory);
        _filePath = Path.Combine(appDataDirectory, "settings.json");
    }

    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        try
        {
            var loaded = await AtomicJsonStorage.ReadAsync<AppSettings>(_filePath, ct).ConfigureAwait(false);
            return loaded ?? new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await AtomicJsonStorage.WriteAtomicAsync(_filePath, settings, ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose()
    {
        _writeLock.Dispose();
    }
}
