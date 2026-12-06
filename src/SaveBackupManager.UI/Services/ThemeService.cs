using Avalonia;
using Avalonia.Media;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.UI.Services;

public sealed class ThemeService : IThemeService
{
    private const string DefaultBgHex = "#17181E";
    private const string DefaultFgHex = "#F3F4F6";
    private const string DefaultAccentHex = "#FF6B35";

    public (string BackgroundHex, string ForegroundHex, string AccentHex) GetPresetColors(ThemePreset preset) =>
        preset switch
        {
            ThemePreset.ObsidianBlue => ("#0E0F12", "#F3F4F6", "#3B82F6"),
            ThemePreset.RoseSlate => ("#16141A", "#F5F3F7", "#F43F5E"),
            ThemePreset.EmeraldNight => ("#101715", "#F0FDF4", "#10B981"),
            _ => (DefaultBgHex, DefaultFgHex, DefaultAccentHex)
        };

    public void ApplyTheme(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.ThemePreset == ThemePreset.Custom)
        {
            ApplyColors(settings.BackgroundHex, settings.ForegroundHex, settings.AccentHex);
        }
        else
        {
            var (bg, fg, accent) = GetPresetColors(settings.ThemePreset);
            ApplyColors(bg, fg, accent);
        }
    }

    public void ApplyColors(string backgroundHex, string foregroundHex, string accentHex)
    {
        if (Application.Current is null)
        {
            return;
        }

        var bg = ParseOrDefault(backgroundHex, DefaultBgHex);
        var fg = ParseOrDefault(foregroundHex, DefaultFgHex);
        var accent = ParseOrDefault(accentHex, DefaultAccentHex);

        var bgSurface = Blend(bg, fg, 0.055);
        var bgElevated = Blend(bg, fg, 0.095);
        var bgElevatedHover = Blend(bg, fg, 0.14);
        var bgSelected = Blend(bgSurface, accent, 0.14);

        var borderSubtle = Blend(bg, fg, 0.12);
        var borderHover = Blend(bg, fg, 0.22);

        var textSecondary = Blend(fg, bg, 0.40);
        var textMuted = Blend(fg, bg, 0.58);

        var accentHover = Lighten(accent, 0.07);
        var accentPressed = Darken(accent, 0.08);
        var accentSubtle = Color.FromArgb(0x24, accent.R, accent.G, accent.B);
        var accentBorderSubtle = Color.FromArgb(0x55, accent.R, accent.G, accent.B);

        var resources = Application.Current.Resources;

        resources["BgCanvas"] = new SolidColorBrush(bg);
        resources["BgSurface"] = new SolidColorBrush(bgSurface);
        resources["BgElevated"] = new SolidColorBrush(bgElevated);
        resources["BgElevatedHover"] = new SolidColorBrush(bgElevatedHover);
        resources["BgSelected"] = new SolidColorBrush(bgSelected);

        resources["BorderSubtle"] = new SolidColorBrush(borderSubtle);
        resources["BorderHover"] = new SolidColorBrush(borderHover);
        resources["BorderFocus"] = new SolidColorBrush(accent);

        resources["TextPrimary"] = new SolidColorBrush(fg);
        resources["TextSecondary"] = new SolidColorBrush(textSecondary);
        resources["TextMuted"] = new SolidColorBrush(textMuted);

        resources["AccentPrimary"] = new SolidColorBrush(accent);
        resources["AccentHover"] = new SolidColorBrush(accentHover);
        resources["AccentPressed"] = new SolidColorBrush(accentPressed);
        resources["AccentSubtle"] = new SolidColorBrush(accentSubtle);
        resources["AccentBorderSubtle"] = new SolidColorBrush(accentBorderSubtle);

        resources["HeroFallbackBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Blend(bgSurface, accent, 0.18), 0.0),
                new GradientStop(bgSurface, 0.55),
                new GradientStop(bg, 1.0)
            }
        };

        resources["HeroScrimBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x40, bg.R, bg.G, bg.B), 0.0),
                new GradientStop(Color.FromArgb(0xE0, bg.R, bg.G, bg.B), 0.55),
                new GradientStop(Color.FromArgb(0xFA, bg.R, bg.G, bg.B), 1.0)
            }
        };
    }

    private static Color ParseOrDefault(string? hex, string fallbackHex)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex.Trim(), out var parsed))
        {
            return parsed;
        }

        return Color.Parse(fallbackHex);
    }

    private static Color Blend(Color from, Color to, double amount)
    {
        var t = Math.Clamp(amount, 0.0, 1.0);
        return Color.FromArgb(
            255,
            (byte)Math.Round(from.R + (to.R - from.R) * t),
            (byte)Math.Round(from.G + (to.G - from.G) * t),
            (byte)Math.Round(from.B + (to.B - from.B) * t));
    }

    private static Color Lighten(Color color, double amount) =>
        Blend(color, Colors.White, amount);

    private static Color Darken(Color color, double amount) =>
        Blend(color, Colors.Black, amount);
}
