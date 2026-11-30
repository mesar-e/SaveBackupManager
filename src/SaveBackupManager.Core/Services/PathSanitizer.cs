using System.Text;

namespace SaveBackupManager.Core.Services;

public static class PathSanitizer
{
    private static readonly HashSet<char> InvalidChars = BuildInvalidCharSet();

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static HashSet<char> BuildInvalidCharSet()
    {
        var set = new HashSet<char>(Path.GetInvalidFileNameChars());
        foreach (var c in new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' })
        {
            set.Add(c);
        }

        return set;
    }

    public static string SanitizeSegment(string? name, string fallback = "Unnamed")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return fallback;
        }

        var sb = new StringBuilder(name.Length);
        var lastWasUnderscore = false;
        var lastWasWhitespace = false;

        foreach (var ch in name.Trim())
        {
            if (ch < 0x20 || InvalidChars.Contains(ch))
            {
                if (!lastWasUnderscore)
                {
                    sb.Append('_');
                    lastWasUnderscore = true;
                    lastWasWhitespace = false;
                }
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (!lastWasWhitespace)
                {
                    sb.Append(' ');
                    lastWasWhitespace = true;
                    lastWasUnderscore = false;
                }
            }
            else if (ch == '_')
            {
                if (!lastWasUnderscore)
                {
                    sb.Append('_');
                    lastWasUnderscore = true;
                    lastWasWhitespace = false;
                }
            }
            else
            {
                sb.Append(ch);
                lastWasUnderscore = false;
                lastWasWhitespace = false;
            }
        }

        var result = sb.ToString().Trim().TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(result))
        {
            return fallback;
        }

        var baseName = result.Split('.', 2)[0];
        if (ReservedDeviceNames.Contains(baseName))
        {
            result = "_" + result;
        }

        return result;
    }

    public static string CreateSlug(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "game";
        }

        var sb = new StringBuilder(name.Length);
        var lastWasDash = false;

        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastWasDash = false;
            }
            else if (!lastWasDash && sb.Length > 0)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        var slug = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(slug) ? "game" : slug;
    }
}
