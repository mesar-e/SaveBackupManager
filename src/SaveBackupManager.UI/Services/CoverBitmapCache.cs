using System.Collections.Concurrent;
using Avalonia.Media.Imaging;

namespace SaveBackupManager.UI.Services;

public sealed class CoverBitmapCache
{
    private readonly ConcurrentDictionary<string, Task<Bitmap?>> _cache = new(StringComparer.OrdinalIgnoreCase);

    public Task<Bitmap?> GetOrLoadAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return Task.FromResult<Bitmap?>(null);
        }

        return _cache.GetOrAdd(path, static p => Task.Run(() => DecodeBitmap(p)));
    }

    public void Invalidate(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            _cache.TryRemove(path, out _);
        }
    }

    private static Bitmap? DecodeBitmap(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }
}
