using SaveBackupManager.Core.Models;

namespace SaveBackupManager.UI.Services;

public interface IThemeService
{
    (string BackgroundHex, string ForegroundHex, string AccentHex) GetPresetColors(ThemePreset preset);
    void ApplyTheme(AppSettings settings);
    void ApplyColors(string backgroundHex, string foregroundHex, string accentHex);
}
