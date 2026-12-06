using System.Globalization;
using System.Text.RegularExpressions;
using SaveBackupManager.Core.Models;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace SaveBackupManager.Core.Services;

public static partial class LudusaviManifestConverter
{
    private static readonly HashSet<string> RootTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "<winUserProfile>",
        "<winDocuments>",
        "<winAppData>",
        "<winLocalAppData>",
        "<winLocalAppDataLow>",
        "<winSavedGames>",
        "<winPublic>",
        "<winProgramData>",
        "<steamUserdata>"
    };

    private static readonly HashSet<string> SupportedTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "<winUserProfile>",
        "<winDocuments>",
        "<winAppData>",
        "<winLocalAppData>",
        "<winLocalAppDataLow>",
        "<winSavedGames>",
        "<winPublic>",
        "<winProgramData>",
        "<steamUserdata>",
        "<osUserName>",
        "<storeUserId>",
        "<userId>"
    };

    private static readonly HashSet<string> BroadContainerPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "<winUserProfile>/Documents",
        "<winUserProfile>/Saved Games",
        "<winUserProfile>/AppData",
        "<winUserProfile>/AppData/Local",
        "<winUserProfile>/AppData/LocalLow",
        "<winUserProfile>/AppData/Roaming",
        "C:/Users",
        "C:/Users/Public",
        "C:/ProgramData",
        "C:/Program Files",
        "C:/Program Files (x86)"
    };

    private static readonly string[] ForbiddenTokens =
    [
        "<base>",
        "<game>",
        "<root>",
        "<xdgConfig>",
        "<xdgData>",
        "<winDir>"
    ];

    public static ManifestFile ConvertFromYaml(string yamlContent)
    {
        ArgumentNullException.ThrowIfNull(yamlContent);
        using var reader = new StringReader(yamlContent);
        return ConvertFromYaml(reader);
    }

    public static ManifestFile ConvertFromYaml(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var parser = new Parser(reader);
        var entries = new List<ManifestEntry>();
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!parser.MoveNext())
        {
            return CreateManifestFile(entries);
        }

        if (parser.Current is StreamStart)
        {
            parser.MoveNext();
        }

        while (parser.Current is not null and not StreamEnd)
        {
            if (parser.Current is DocumentStart)
            {
                parser.MoveNext();
                if (parser.Current is MappingStart)
                {
                    ParseRootMapping(parser, entries, usedIds);
                }

                while (parser.Current is not null and not DocumentEnd and not StreamEnd)
                {
                    parser.SkipThisAndNestedEvents();
                }

                if (parser.Current is DocumentEnd)
                {
                    parser.MoveNext();
                }
            }
            else if (parser.Current is MappingStart)
            {
                ParseRootMapping(parser, entries, usedIds);
            }
            else
            {
                parser.MoveNext();
            }
        }

        return CreateManifestFile(entries);
    }

    private static ManifestFile CreateManifestFile(List<ManifestEntry> entries) =>
        new()
        {
            SchemaVersion = 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            Games = entries
        };

    private static void ParseRootMapping(
        IParser parser,
        List<ManifestEntry> entries,
        HashSet<string> usedIds)
    {
        parser.Consume<MappingStart>();

        while (parser.Current is not MappingEnd and not StreamEnd)
        {
            if (parser.Current is not Scalar gameScalar)
            {
                parser.SkipThisAndNestedEvents();
                if (parser.Current is not MappingEnd and not StreamEnd)
                {
                    parser.SkipThisAndNestedEvents();
                }
                continue;
            }

            var gameName = gameScalar.Value.Trim();
            parser.MoveNext();

            if (string.IsNullOrWhiteSpace(gameName) || parser.Current is not MappingStart)
            {
                parser.SkipThisAndNestedEvents();
                continue;
            }

            var (templates, steamAppId) = ParseGameMapping(parser);
            if (templates.Count == 0)
            {
                continue;
            }

            var id = GenerateUniqueSlug(gameName, usedIds);
            entries.Add(new ManifestEntry
            {
                Id = id,
                Name = gameName,
                SavePathTemplates = templates,
                ProcessNames = [],
                SteamAppId = steamAppId
            });
        }

        if (parser.Current is MappingEnd)
        {
            parser.MoveNext();
        }
    }

    private static (List<string> Templates, int? SteamAppId) ParseGameMapping(IParser parser)
    {
        parser.Consume<MappingStart>();

        var templates = new List<string>();
        var seenTemplates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int? steamAppId = null;

        while (parser.Current is not MappingEnd and not StreamEnd)
        {
            if (parser.Current is not Scalar sectionScalar)
            {
                parser.SkipThisAndNestedEvents();
                if (parser.Current is not MappingEnd and not StreamEnd)
                {
                    parser.SkipThisAndNestedEvents();
                }
                continue;
            }

            var sectionName = sectionScalar.Value;
            parser.MoveNext();

            if (string.Equals(sectionName, "files", StringComparison.Ordinal))
            {
                ParseFilesMapping(parser, templates, seenTemplates);
            }
            else if (string.Equals(sectionName, "steam", StringComparison.Ordinal))
            {
                steamAppId = ParseSteamMapping(parser) ?? steamAppId;
            }
            else
            {
                parser.SkipThisAndNestedEvents();
            }
        }

        if (parser.Current is MappingEnd)
        {
            parser.MoveNext();
        }

        return (templates, steamAppId);
    }

    private static void ParseFilesMapping(
        IParser parser,
        List<string> templates,
        HashSet<string> seenTemplates)
    {
        if (parser.Current is not MappingStart)
        {
            parser.SkipThisAndNestedEvents();
            return;
        }

        parser.Consume<MappingStart>();

        while (parser.Current is not MappingEnd and not StreamEnd)
        {
            if (parser.Current is not Scalar pathScalar)
            {
                parser.SkipThisAndNestedEvents();
                if (parser.Current is not MappingEnd and not StreamEnd)
                {
                    parser.SkipThisAndNestedEvents();
                }
                continue;
            }

            var rawPath = pathScalar.Value;
            parser.MoveNext();

            var eligible = ParseFileRuleMapping(parser);
            if (!eligible)
            {
                continue;
            }

            var normalized = TryNormalizeLudusaviPath(rawPath);
            if (normalized is not null && seenTemplates.Add(normalized))
            {
                templates.Add(normalized);
            }
        }

        if (parser.Current is MappingEnd)
        {
            parser.MoveNext();
        }
    }

    private static bool ParseFileRuleMapping(IParser parser)
    {
        if (parser.Current is not MappingStart)
        {
            parser.SkipThisAndNestedEvents();
            return true;
        }

        parser.Consume<MappingStart>();

        var hasWhenItems = false;
        var anyWindowsOrUnspecified = false;
        var hasTags = false;
        var hasSaveTag = false;

        while (parser.Current is not MappingEnd and not StreamEnd)
        {
            if (parser.Current is not Scalar keyScalar)
            {
                parser.SkipThisAndNestedEvents();
                if (parser.Current is not MappingEnd and not StreamEnd)
                {
                    parser.SkipThisAndNestedEvents();
                }
                continue;
            }

            var key = keyScalar.Value;
            parser.MoveNext();

            if (string.Equals(key, "when", StringComparison.Ordinal))
            {
                var (itemCount, matchesWindows) = ParseWhenSequence(parser);
                if (itemCount > 0)
                {
                    hasWhenItems = true;
                    if (matchesWindows)
                    {
                        anyWindowsOrUnspecified = true;
                    }
                }
            }
            else if (string.Equals(key, "tags", StringComparison.Ordinal))
            {
                var (tagCount, containsSave) = ParseTagsSequence(parser);
                if (tagCount > 0)
                {
                    hasTags = true;
                    if (containsSave)
                    {
                        hasSaveTag = true;
                    }
                }
            }
            else
            {
                parser.SkipThisAndNestedEvents();
            }
        }

        if (parser.Current is MappingEnd)
        {
            parser.MoveNext();
        }

        var osEligible = !hasWhenItems || anyWindowsOrUnspecified;
        var tagEligible = !hasTags || hasSaveTag;
        return osEligible && tagEligible;
    }

    private static (int ItemCount, bool AnyWindowsOrUnspecified) ParseWhenSequence(IParser parser)
    {
        if (parser.Current is not SequenceStart)
        {
            parser.SkipThisAndNestedEvents();
            return (0, false);
        }

        parser.Consume<SequenceStart>();

        var count = 0;
        var matchesWindows = false;

        while (parser.Current is not SequenceEnd and not StreamEnd)
        {
            if (parser.Current is not MappingStart)
            {
                parser.SkipThisAndNestedEvents();
                continue;
            }

            count++;
            parser.Consume<MappingStart>();

            string? os = null;
            while (parser.Current is not MappingEnd and not StreamEnd)
            {
                if (parser.Current is not Scalar condKey)
                {
                    parser.SkipThisAndNestedEvents();
                    if (parser.Current is not MappingEnd and not StreamEnd)
                    {
                        parser.SkipThisAndNestedEvents();
                    }
                    continue;
                }

                var keyName = condKey.Value;
                parser.MoveNext();

                if (string.Equals(keyName, "os", StringComparison.Ordinal) && parser.Current is Scalar osScalar)
                {
                    os = osScalar.Value;
                    parser.MoveNext();
                }
                else
                {
                    parser.SkipThisAndNestedEvents();
                }
            }

            if (parser.Current is MappingEnd)
            {
                parser.MoveNext();
            }

            if (string.IsNullOrWhiteSpace(os) || string.Equals(os, "windows", StringComparison.OrdinalIgnoreCase))
            {
                matchesWindows = true;
            }
        }

        if (parser.Current is SequenceEnd)
        {
            parser.MoveNext();
        }

        return (count, matchesWindows);
    }

    private static (int TagCount, bool HasSaveTag) ParseTagsSequence(IParser parser)
    {
        if (parser.Current is not SequenceStart)
        {
            parser.SkipThisAndNestedEvents();
            return (0, false);
        }

        parser.Consume<SequenceStart>();

        var count = 0;
        var hasSave = false;

        while (parser.Current is not SequenceEnd and not StreamEnd)
        {
            if (parser.Current is Scalar tagScalar)
            {
                count++;
                if (string.Equals(tagScalar.Value, "save", StringComparison.OrdinalIgnoreCase))
                {
                    hasSave = true;
                }
                parser.MoveNext();
            }
            else
            {
                parser.SkipThisAndNestedEvents();
            }
        }

        if (parser.Current is SequenceEnd)
        {
            parser.MoveNext();
        }

        return (count, hasSave);
    }

    private static int? ParseSteamMapping(IParser parser)
    {
        if (parser.Current is not MappingStart)
        {
            parser.SkipThisAndNestedEvents();
            return null;
        }

        parser.Consume<MappingStart>();

        int? appId = null;
        while (parser.Current is not MappingEnd and not StreamEnd)
        {
            if (parser.Current is not Scalar keyScalar)
            {
                parser.SkipThisAndNestedEvents();
                if (parser.Current is not MappingEnd and not StreamEnd)
                {
                    parser.SkipThisAndNestedEvents();
                }
                continue;
            }

            var key = keyScalar.Value;
            parser.MoveNext();

            if (string.Equals(key, "id", StringComparison.Ordinal) &&
                parser.Current is Scalar idScalar &&
                int.TryParse(idScalar.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                parsed > 0)
            {
                appId = parsed;
                parser.MoveNext();
            }
            else
            {
                parser.SkipThisAndNestedEvents();
            }
        }

        if (parser.Current is MappingEnd)
        {
            parser.MoveNext();
        }

        return appId;
    }

    public static string? TryNormalizeLudusaviPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        var path = rawPath.Trim().Replace('\\', '/');

        path = ReplacePrefixIgnoreCase(path, "<root>/userdata/<storeUserId>", "<steamUserdata>");
        path = ReplacePrefixIgnoreCase(path, "<root>/userdata/<userId>", "<steamUserdata>");
        path = ReplacePrefixIgnoreCase(path, "<root>/userdata/*", "<steamUserdata>");
        path = ReplacePrefixIgnoreCase(path, "<winDir>/Users/<osUserName>", "<winUserProfile>");
        path = ReplacePrefixIgnoreCase(path, "C:/Users/<osUserName>", "<winUserProfile>");
        path = ReplacePrefixIgnoreCase(path, "C:/ProgramData", "<winProgramData>");
        path = ReplacePrefixIgnoreCase(path, "<home>", "<winUserProfile>");

        if (path.StartsWith('/'))
        {
            return null;
        }

        foreach (var forbidden in ForbiddenTokens)
        {
            if (path.Contains(forbidden, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        // Skip non-Windows paths mapped under <winUserProfile> (e.g. macOS Library or Linux dotfiles).
        if (path.StartsWith("<winUserProfile>/Library/", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("<winUserProfile>/.config/", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("<winUserProfile>/.local/", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("<winUserProfile>/.var/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Verify all remaining <...> tokens are supported placeholders.
        foreach (Match match in TokenRegex().Matches(path))
        {
            if (!SupportedTokens.Contains(match.Value))
            {
                return null;
            }
        }

        // Strip trailing wildcard file globs (e.g. /*, /**, /*.sav, /*.*), preserving non-glob files & middle wildcards.
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (segments.Count < 2)
        {
            return null;
        }

        var rootSegment = segments[0];
        var hasValidRoot = RootTokens.Contains(rootSegment) ||
                           EnvVarRegex().IsMatch(rootSegment) ||
                           (rootSegment.Length == 2 && char.IsAsciiLetter(rootSegment[0]) && rootSegment[1] == ':');
        if (!hasValidRoot)
        {
            return null;
        }

        while (segments.Count > 1 && segments[^1].Contains('*'))
        {
            segments.RemoveAt(segments.Count - 1);
        }

        // Never yield a bare root token (e.g. <winDocuments>) or bare drive root (e.g. C:) with no subfolder.
        if (segments.Count < 2)
        {
            return null;
        }

        var rebuilt = string.Join('/', segments);
        if (BroadContainerPaths.Contains(rebuilt))
        {
            return null;
        }

        return rebuilt;
    }

    private static string ReplacePrefixIgnoreCase(string input, string prefix, string replacement)
    {
        if (input.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            (input.Length == prefix.Length || input[prefix.Length] == '/'))
        {
            return replacement + input[prefix.Length..];
        }

        return input;
    }

    private static string GenerateUniqueSlug(string name, HashSet<string> usedIds)
    {
        var baseSlug = PathSanitizer.CreateSlug(name);
        if (usedIds.Add(baseSlug))
        {
            return baseSlug;
        }

        var suffix = 2;
        while (true)
        {
            var candidate = $"{baseSlug}-{suffix}";
            if (usedIds.Add(candidate))
            {
                return candidate;
            }

            suffix++;
        }
    }

    [GeneratedRegex(@"<[^<>]+>")]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"^%[A-Za-z0-9_]+%$")]
    private static partial Regex EnvVarRegex();
}
