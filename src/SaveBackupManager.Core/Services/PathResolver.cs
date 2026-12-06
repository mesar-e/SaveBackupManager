using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SaveBackupManager.Core.Abstractions;

namespace SaveBackupManager.Core.Services;

public sealed record PathResolverEnvironment
{
    private const string SteamRegistrySubKey = @"Software\Valve\Steam";
    private const string SteamRegistryValue = "SteamPath";
    private const uint RrfRtRegSz = 0x00000002;
    private static readonly UIntPtr HkeyCurrentUser = new(0x80000001u);

    public string UserProfile { get; init; } = string.Empty;
    public string Documents { get; init; } = string.Empty;
    public string AppData { get; init; } = string.Empty;
    public string LocalAppData { get; init; } = string.Empty;
    public string LocalAppDataLow { get; init; } = string.Empty;
    public string SavedGames { get; init; } = string.Empty;
    public string Public { get; init; } = string.Empty;
    public string ProgramData { get; init; } = string.Empty;
    public string OsUserName { get; init; } = string.Empty;
    public IReadOnlyList<string> SteamUserdataRoots { get; init; } = [];
    public Func<string, string> ExpandEnvironmentVariables { get; init; } = Environment.ExpandEnvironmentVariables;

    public static PathResolverEnvironment CreateDefault()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var localAppDataLow = string.IsNullOrWhiteSpace(userProfile)
            ? string.Empty
            : Path.Combine(userProfile, "AppData", "LocalLow");
        var savedGames = string.IsNullOrWhiteSpace(userProfile)
            ? string.Empty
            : Path.Combine(userProfile, "Saved Games");
        var publicDir = Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public";
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var osUserName = Environment.UserName;

        return new PathResolverEnvironment
        {
            UserProfile = userProfile,
            Documents = documents,
            AppData = appData,
            LocalAppData = localAppData,
            LocalAppDataLow = localAppDataLow,
            SavedGames = savedGames,
            Public = publicDir,
            ProgramData = programData,
            OsUserName = osUserName,
            SteamUserdataRoots = DiscoverSteamUserdataRoots(),
            ExpandEnvironmentVariables = Environment.ExpandEnvironmentVariables
        };
    }

    private static IReadOnlyList<string> DiscoverSteamUserdataRoots() =>
        DiscoverExistingSteamSubdirectories("userdata");

    internal static IReadOnlyList<string> DiscoverExistingSteamSubdirectories(params string[] relativeSegments)
    {
        var candidates = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            var registrySteamPath = TryReadHkcuString(SteamRegistrySubKey, SteamRegistryValue);
            if (!string.IsNullOrWhiteSpace(registrySteamPath))
            {
                candidates.Add(Path.Combine([registrySteamPath, .. relativeSegments]));
            }

            candidates.Add(Path.Combine([@"C:\Program Files (x86)\Steam", .. relativeSegments]));
            candidates.Add(Path.Combine([@"C:\Program Files\Steam", .. relativeSegments]));
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                candidates.Add(Path.Combine([home, ".steam", "steam", .. relativeSegments]));
                candidates.Add(Path.Combine([home, ".local", "share", "Steam", .. relativeSegments]));
            }
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var existing = new List<string>();

        foreach (var candidate in candidates)
        {
            try
            {
                var normalized = Path.GetFullPath(candidate)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (seen.Add(normalized) && Directory.Exists(normalized))
                {
                    existing.Add(normalized);
                }
            }
            catch
            {
                // Skip invalid candidate paths.
            }
        }

        return existing;
    }

    private static string? TryReadHkcuString(string subKey, string valueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            uint byteCount = 0;
            var queryResult = RegGetValueW(
                HkeyCurrentUser,
                subKey,
                valueName,
                RrfRtRegSz,
                out _,
                null,
                ref byteCount);

            if (queryResult != 0 || byteCount == 0)
            {
                return null;
            }

            var buffer = new char[(byteCount + 1) / sizeof(char)];
            var readResult = RegGetValueW(
                HkeyCurrentUser,
                subKey,
                valueName,
                RrfRtRegSz,
                out _,
                buffer,
                ref byteCount);

            if (readResult != 0)
            {
                return null;
            }

            var value = new string(buffer).TrimEnd('\0');
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int RegGetValueW(
        UIntPtr hkey,
        string? lpSubKey,
        string? lpValue,
        uint dwFlags,
        out uint pdwType,
        char[]? pvData,
        ref uint pcbData);
}

public sealed partial class PathResolver : IPathResolver
{
    private const string SteamUserdataToken = "<steamUserdata>";
    private const string StoreUserIdToken = "<storeUserId>";
    private const string UserIdToken = "<userId>";
    private const int MaxWildcardDepth = 3;

    private readonly PathResolverEnvironment _env;
    private readonly (string Token, string Value)[] _placeholders;
    private readonly IReadOnlyList<string> _steamUserdataAccountDirs;

    public PathResolver()
        : this(PathResolverEnvironment.CreateDefault())
    {
    }

    public PathResolver(PathResolverEnvironment environment)
    {
        _env = environment ?? throw new ArgumentNullException(nameof(environment));
        _placeholders =
        [
            ("<winUserProfile>", _env.UserProfile),
            ("<home>", _env.UserProfile),
            ("<winDocuments>", _env.Documents),
            ("<winAppData>", _env.AppData),
            ("<winLocalAppData>", _env.LocalAppData),
            ("<winLocalAppDataLow>", _env.LocalAppDataLow),
            ("<winSavedGames>", _env.SavedGames),
            ("<winPublic>", _env.Public),
            ("<winProgramData>", _env.ProgramData),
            ("<osUserName>", _env.OsUserName)
        ];

        _steamUserdataAccountDirs = PrecomputeSteamAccountDirs(_env.SteamUserdataRoots);
    }

    public IReadOnlyList<string> ResolvePaths(IEnumerable<string> templates)
    {
        ArgumentNullException.ThrowIfNull(templates);

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var results = new List<string>();

        foreach (var template in templates)
        {
            if (string.IsNullOrWhiteSpace(template))
            {
                continue;
            }

            foreach (var candidate in ExpandTemplate(template.Trim()))
            {
                var normalized = TryNormalize(candidate);
                if (normalized is not null && seen.Add(normalized))
                {
                    results.Add(normalized);
                }
            }
        }

        return results;
    }

    private static IReadOnlyList<string> PrecomputeSteamAccountDirs(IReadOnlyList<string> steamUserdataRoots)
    {
        if (steamUserdataRoots.Count == 0)
        {
            return [];
        }

        var accounts = new List<string>();
        foreach (var root in steamUserdataRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            try
            {
                foreach (var accountDir in Directory.EnumerateDirectories(root))
                {
                    var folderName = Path.GetFileName(accountDir);
                    if (!string.IsNullOrEmpty(folderName) && folderName.All(char.IsAsciiDigit))
                    {
                        accounts.Add(accountDir);
                    }
                }
            }
            catch
            {
                // Skip unreadable root.
            }
        }

        return accounts;
    }

    private IEnumerable<string> ExpandTemplate(string template)
    {
        var steamIndex = template.IndexOf(SteamUserdataToken, StringComparison.OrdinalIgnoreCase);
        if (steamIndex >= 0)
        {
            var suffix = template[(steamIndex + SteamUserdataToken.Length)..].TrimStart('/', '\\');
            foreach (var accountDir in _steamUserdataAccountDirs)
            {
                var combined = string.IsNullOrEmpty(suffix)
                    ? accountDir
                    : Path.Combine(accountDir, suffix);

                var expanded = ExpandStandardAndEnv(combined);
                if (expanded is null)
                {
                    continue;
                }

                foreach (var finalPath in ExpandWildcardIfNeeded(expanded))
                {
                    yield return finalPath;
                }
            }

            yield break;
        }

        var single = ExpandStandardAndEnv(template);
        if (single is null)
        {
            yield break;
        }

        foreach (var finalPath in ExpandWildcardIfNeeded(single))
        {
            yield return finalPath;
        }
    }

    private string? ExpandStandardAndEnv(string input)
    {
        var expanded = input;

        if (expanded.Contains('<'))
        {
            foreach (var (token, value) in _placeholders)
            {
                if (!string.IsNullOrWhiteSpace(value) &&
                    expanded.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    expanded = expanded.Replace(token, value, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        if (expanded.Contains('%'))
        {
            expanded = _env.ExpandEnvironmentVariables(expanded);
        }

        if (expanded.Contains('<'))
        {
            foreach (Match match in UnresolvedPlaceholderRegex().Matches(expanded))
            {
                if (!string.Equals(match.Value, StoreUserIdToken, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(match.Value, UserIdToken, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }
        }

        return expanded;
    }

    private static IEnumerable<string> ExpandWildcardIfNeeded(string expanded)
    {
        if (!ContainsWildcard(expanded))
        {
            yield return expanded;
            yield break;
        }

        var unified = expanded
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        var root = Path.GetPathRoot(unified);
        if (string.IsNullOrEmpty(root))
        {
            yield break;
        }

        var remainder = unified[root.Length..];
        var segments = remainder.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var firstWildcardIndex = -1;
        for (var i = 0; i < segments.Length; i++)
        {
            if (IsWildcardSegment(segments[i]))
            {
                firstWildcardIndex = i;
                break;
            }
        }

        if (firstWildcardIndex < 0)
        {
            yield return expanded;
            yield break;
        }

        var prefixPath = firstWildcardIndex == 0
            ? root
            : Path.Combine([root, .. segments[..firstWildcardIndex]]);

        if (!Directory.Exists(prefixPath))
        {
            yield break;
        }

        foreach (var match in ExpandWildcardSegments(prefixPath, segments, firstWildcardIndex, wildcardDepth: 0))
        {
            yield return match;
        }
    }

    private static IEnumerable<string> ExpandWildcardSegments(
        string currentDir,
        string[] segments,
        int index,
        int wildcardDepth)
    {
        if (index >= segments.Length)
        {
            yield return currentDir;
            yield break;
        }

        var seg = segments[index];
        if (IsWildcardSegment(seg))
        {
            if (wildcardDepth >= MaxWildcardDepth)
            {
                yield break;
            }

            var pattern = (string.Equals(seg, StoreUserIdToken, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(seg, UserIdToken, StringComparison.OrdinalIgnoreCase))
                ? "*"
                : seg;

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir, pattern);
            }
            catch
            {
                yield break;
            }

            foreach (var subDir in subDirs)
            {
                foreach (var nested in ExpandWildcardSegments(subDir, segments, index + 1, wildcardDepth + 1))
                {
                    yield return nested;
                }
            }
        }
        else
        {
            var nextPath = Path.Combine(currentDir, seg);
            if (index == segments.Length - 1)
            {
                if (Directory.Exists(nextPath) || File.Exists(nextPath))
                {
                    yield return nextPath;
                }
            }
            else if (Directory.Exists(nextPath))
            {
                foreach (var nested in ExpandWildcardSegments(nextPath, segments, index + 1, wildcardDepth))
                {
                    yield return nested;
                }
            }
        }
    }

    private static bool ContainsWildcard(string path) =>
        path.Contains('*') ||
        path.Contains(StoreUserIdToken, StringComparison.OrdinalIgnoreCase) ||
        path.Contains(UserIdToken, StringComparison.OrdinalIgnoreCase);

    private static bool IsWildcardSegment(string segment) =>
        segment.Contains('*') ||
        string.Equals(segment, StoreUserIdToken, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(segment, UserIdToken, StringComparison.OrdinalIgnoreCase);

    private static string? TryNormalize(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate) ||
            (candidate.Contains('<') && UnresolvedPlaceholderRegex().IsMatch(candidate)))
        {
            return null;
        }

        try
        {
            var unified = candidate
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);

            var fullPath = Path.GetFullPath(unified);
            var root = Path.GetPathRoot(fullPath);

            if (!string.Equals(fullPath, root, StringComparison.Ordinal))
            {
                fullPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            return string.IsNullOrWhiteSpace(fullPath) ? null : fullPath;
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(@"<[^<>]+>")]
    private static partial Regex UnresolvedPlaceholderRegex();
}
