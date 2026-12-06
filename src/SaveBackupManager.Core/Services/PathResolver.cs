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

        return new PathResolverEnvironment
        {
            UserProfile = userProfile,
            Documents = documents,
            AppData = appData,
            LocalAppData = localAppData,
            LocalAppDataLow = localAppDataLow,
            SavedGames = savedGames,
            Public = publicDir,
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

    private readonly PathResolverEnvironment _env;
    private readonly (string Token, string Value)[] _placeholders;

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
            ("<winDocuments>", _env.Documents),
            ("<winAppData>", _env.AppData),
            ("<winLocalAppData>", _env.LocalAppData),
            ("<winLocalAppDataLow>", _env.LocalAppDataLow),
            ("<winSavedGames>", _env.SavedGames),
            ("<winPublic>", _env.Public)
        ];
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

    private IEnumerable<string> ExpandTemplate(string template)
    {
        var steamIndex = template.IndexOf(SteamUserdataToken, StringComparison.OrdinalIgnoreCase);
        if (steamIndex >= 0)
        {
            var suffix = template[(steamIndex + SteamUserdataToken.Length)..].TrimStart('/', '\\');
            foreach (var root in _env.SteamUserdataRoots)
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                {
                    continue;
                }

                IEnumerable<string> subDirs;
                try
                {
                    subDirs = Directory.EnumerateDirectories(root);
                }
                catch
                {
                    continue;
                }

                foreach (var accountDir in subDirs)
                {
                    var folderName = Path.GetFileName(accountDir);
                    if (string.IsNullOrEmpty(folderName) || !folderName.All(char.IsAsciiDigit))
                    {
                        continue;
                    }

                    var combined = string.IsNullOrEmpty(suffix)
                        ? accountDir
                        : Path.Combine(accountDir, suffix);

                    var expanded = ExpandStandardAndEnv(combined);
                    if (expanded is not null)
                    {
                        yield return expanded;
                    }
                }
            }

            yield break;
        }

        var single = ExpandStandardAndEnv(template);
        if (single is not null)
        {
            yield return single;
        }
    }

    private string? ExpandStandardAndEnv(string input)
    {
        var expanded = input;

        foreach (var (token, value) in _placeholders)
        {
            if (!string.IsNullOrWhiteSpace(value) &&
                expanded.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                expanded = expanded.Replace(token, value, StringComparison.OrdinalIgnoreCase);
            }
        }

        expanded = _env.ExpandEnvironmentVariables(expanded);

        if (UnresolvedPlaceholderRegex().IsMatch(expanded))
        {
            return null;
        }

        return expanded;
    }

    private static string? TryNormalize(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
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
