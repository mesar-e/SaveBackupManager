using System.Text.Json;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.Core.Storage;

public sealed class JsonGameLibraryStore : IGameLibraryStore, IDisposable
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public JsonGameLibraryStore()
        : this(AtomicJsonStorage.GetDefaultAppDataDirectory())
    {
    }

    public JsonGameLibraryStore(string appDataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDataDirectory);
        _filePath = Path.Combine(appDataDirectory, "games.json");
    }

    public async Task<IReadOnlyList<GameEntry>> LoadAsync(CancellationToken ct = default)
    {
        try
        {
            var file = await AtomicJsonStorage.ReadAsync<GameLibraryFile>(_filePath, ct).ConfigureAwait(false);
            return file?.Games ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task SaveAsync(IReadOnlyList<GameEntry> games, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(games);

        var file = new GameLibraryFile
        {
            SchemaVersion = 1,
            Games = games.ToList()
        };

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await AtomicJsonStorage.WriteAtomicAsync(_filePath, file, ct).ConfigureAwait(false);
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
