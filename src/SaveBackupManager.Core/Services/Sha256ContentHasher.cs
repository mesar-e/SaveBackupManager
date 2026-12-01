using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SaveBackupManager.Core.Abstractions;

namespace SaveBackupManager.Core.Services;

public sealed class Sha256ContentHasher : IContentHasher
{
    private const int BufferSize = 81920; // 80 KB streaming buffer

    public async Task<string> ComputeHashAsync(
        IReadOnlyList<string> resolvedSavePaths,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(resolvedSavePaths);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];

        AppendInt32(hasher, resolvedSavePaths.Count);

        for (var slotIndex = 0; slotIndex < resolvedSavePaths.Count; slotIndex++)
        {
            ct.ThrowIfCancellationRequested();
            AppendInt32(hasher, slotIndex);

            var slotPath = resolvedSavePaths[slotIndex];
            if (!string.IsNullOrWhiteSpace(slotPath) && File.Exists(slotPath))
            {
                AppendByte(hasher, 1);
                AppendInt32(hasher, 1);
                await HashFileEntryAsync(
                    hasher,
                    slotPath,
                    Path.GetFileName(slotPath),
                    buffer,
                    ct).ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(slotPath) && Directory.Exists(slotPath))
            {
                var entries = Directory.EnumerateFiles(slotPath, "*", SearchOption.AllDirectories)
                    .Select(fullPath => (
                        FullPath: fullPath,
                        RelativePath: Path.GetRelativePath(slotPath, fullPath).Replace('\\', '/')))
                    .OrderBy(entry => entry.RelativePath, StringComparer.Ordinal)
                    .ToList();

                AppendByte(hasher, 1);
                AppendInt32(hasher, entries.Count);

                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    await HashFileEntryAsync(
                        hasher,
                        entry.FullPath,
                        entry.RelativePath,
                        buffer,
                        ct).ConfigureAwait(false);
                }
            }
            else
            {
                AppendByte(hasher, 0);
            }
        }

        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    private static async Task HashFileEntryAsync(
        IncrementalHash hasher,
        string fullPath,
        string relativePath,
        byte[] buffer,
        CancellationToken ct)
    {
        var utf8Bytes = Encoding.UTF8.GetBytes(relativePath);
        AppendInt32(hasher, utf8Bytes.Length);
        hasher.AppendData(utf8Bytes);

        await using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            BufferSize,
            useAsync: true);

        AppendInt64(hasher, stream.Length);

        int bytesRead;
        while ((bytesRead = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            hasher.AppendData(buffer, 0, bytesRead);
        }
    }

    private static void AppendByte(IncrementalHash hasher, byte value)
    {
        Span<byte> scratch = [value];
        hasher.AppendData(scratch);
    }

    private static void AppendInt32(IncrementalHash hasher, int value)
    {
        Span<byte> scratch = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(scratch, value);
        hasher.AppendData(scratch);
    }

    private static void AppendInt64(IncrementalHash hasher, long value)
    {
        Span<byte> scratch = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(scratch, value);
        hasher.AppendData(scratch);
    }
}
