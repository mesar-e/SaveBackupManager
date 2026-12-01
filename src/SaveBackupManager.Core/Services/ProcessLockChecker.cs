using System.ComponentModel;
using System.Diagnostics;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.Core.Services;

public sealed class ProcessLockChecker : IProcessLockChecker
{
    private readonly Func<IReadOnlyCollection<string>> _runningProcessNamesProvider;

    public ProcessLockChecker()
        : this(GetRunningProcessNamesFromOs)
    {
    }

    public ProcessLockChecker(Func<IReadOnlyCollection<string>> runningProcessNamesProvider)
    {
        _runningProcessNamesProvider = runningProcessNamesProvider
            ?? throw new ArgumentNullException(nameof(runningProcessNamesProvider));
    }

    public static string NormalizeProcessName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        var trimmed = rawName.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4].Trim();
        }

        return trimmed;
    }

    public Task<LockCheckResult> CheckAsync(
        IEnumerable<string> processNames,
        IReadOnlyList<string> resolvedSavePaths,
        bool requireWriteAccess,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(processNames);
        ArgumentNullException.ThrowIfNull(resolvedSavePaths);

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();

            var matchedProcesses = FindMatchingRunningProcesses(processNames, ct);
            var lockedFiles = FindLockedFiles(resolvedSavePaths, requireWriteAccess, ct);

            if (matchedProcesses.Count == 0 && lockedFiles.Count == 0)
            {
                return LockCheckResult.Clear;
            }

            return new LockCheckResult(true, matchedProcesses, lockedFiles);
        }, ct);
    }

    private IReadOnlyList<string> FindMatchingRunningProcesses(
        IEnumerable<string> configuredProcessNames,
        CancellationToken ct)
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in configuredProcessNames)
        {
            ct.ThrowIfCancellationRequested();
            var normalized = NormalizeProcessName(raw);
            if (!string.IsNullOrEmpty(normalized))
            {
                targets.Add(normalized);
            }
        }

        if (targets.Count == 0)
        {
            return [];
        }

        var runningRaw = _runningProcessNamesProvider();
        var runningNormalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in runningRaw)
        {
            ct.ThrowIfCancellationRequested();
            var normalized = NormalizeProcessName(raw);
            if (!string.IsNullOrEmpty(normalized))
            {
                runningNormalized.Add(normalized);
            }
        }

        var matches = new List<string>();
        foreach (var target in targets)
        {
            if (runningNormalized.Contains(target))
            {
                matches.Add(target);
            }
        }

        matches.Sort(StringComparer.Ordinal);
        return matches;
    }

    private static IReadOnlyList<string> FindLockedFiles(
        IReadOnlyList<string> resolvedSavePaths,
        bool requireWriteAccess,
        CancellationToken ct)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var locked = new HashSet<string>(comparer);

        foreach (var slotPath in resolvedSavePaths)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(slotPath))
            {
                continue;
            }

            if (File.Exists(slotPath))
            {
                ProbeFile(slotPath, requireWriteAccess, locked);
            }
            else if (Directory.Exists(slotPath))
            {
                try
                {
                    foreach (var filePath in Directory.EnumerateFiles(slotPath, "*", SearchOption.AllDirectories))
                    {
                        ct.ThrowIfCancellationRequested();
                        ProbeFile(filePath, requireWriteAccess, locked);
                    }
                }
                catch (DirectoryNotFoundException)
                {
                    // Transient directory removal mid-scan.
                }
                catch (UnauthorizedAccessException)
                {
                    locked.Add(slotPath);
                }
                catch (IOException)
                {
                    locked.Add(slotPath);
                }
            }
        }

        var result = locked.ToList();
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static void ProbeFile(string filePath, bool requireWriteAccess, HashSet<string> locked)
    {
        try
        {
            if (requireWriteAccess)
            {
                var attributes = File.GetAttributes(filePath);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    using var readStream = new FileStream(
                        filePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.None);
                }
                else
                {
                    using var writeStream = new FileStream(
                        filePath,
                        FileMode.Open,
                        FileAccess.ReadWrite,
                        FileShare.None);
                }
            }
            else
            {
                using var readStream = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite);
            }
        }
        catch (FileNotFoundException)
        {
            // Transient file removed mid-scan.
        }
        catch (DirectoryNotFoundException)
        {
            // Transient directory removed mid-scan.
        }
        catch (IOException)
        {
            locked.Add(filePath);
        }
        catch (UnauthorizedAccessException)
        {
            locked.Add(filePath);
        }
    }

    private static IReadOnlyCollection<string> GetRunningProcessNamesFromOs()
    {
        var processes = Process.GetProcesses();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var process in processes)
            {
                try
                {
                    var normalized = NormalizeProcessName(process.ProcessName);
                    if (!string.IsNullOrEmpty(normalized))
                    {
                        names.Add(normalized);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Process exited between enumeration and property read.
                }
                catch (Win32Exception)
                {
                    // Access denied or transient system process error.
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }

        return names;
    }
}
