using System.Text.Json;
using System.Text.Json.Serialization;

namespace SaveBackupManager.Core.Storage;

internal static class AtomicJsonStorage
{
    internal static readonly JsonSerializerOptions DefaultOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static string GetDefaultAppDataDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SaveBackupManager");

    internal static async Task WriteAtomicAsync<T>(
        string filePath,
        T value,
        CancellationToken ct = default)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tmpPath = filePath + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                tmpPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, value, DefaultOptions, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tmpPath, filePath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch
            {
                // Ignore cleanup failure when propagating original exception.
            }

            throw;
        }
    }

    internal static async Task<T?> ReadAsync<T>(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
        {
            return default;
        }

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);

        return await JsonSerializer.DeserializeAsync<T>(stream, DefaultOptions, ct).ConfigureAwait(false);
    }
}
