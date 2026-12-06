using System.Globalization;
using System.IO.Compression;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SaveBackupManager.Core.Models;
using SaveBackupManager.UI.Services;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _baseSettings;
    private readonly Func<string, string?, Task<string?>> _pickFolderAsync;
    private readonly Func<AppSettings, Task<ManifestUpdateResult>> _updateManifestAsync;
    private readonly IThemeService _themeService;

    private bool _suppressPresetSync;

    public SettingsViewModel(
        AppSettings currentSettings,
        Func<string, string?, Task<string?>> pickFolderAsync,
        Func<AppSettings, Task<ManifestUpdateResult>> updateManifestAsync,
        IThemeService? themeService = null)
    {
        _baseSettings = currentSettings ?? throw new ArgumentNullException(nameof(currentSettings));
        _pickFolderAsync = pickFolderAsync ?? throw new ArgumentNullException(nameof(pickFolderAsync));
        _updateManifestAsync = updateManifestAsync ?? throw new ArgumentNullException(nameof(updateManifestAsync));
        _themeService = themeService ?? new ThemeService();

        _backupRootPath = currentSettings.BackupRootPath;
        _compressionLevel = currentSettings.CompressionLevel;
        _checkRunningProcesses = currentSettings.CheckRunningProcesses;
        _layoutMode = currentSettings.LayoutMode;
        _lastManifestUpdatedUtc = currentSettings.LastManifestUpdatedUtc;

        _themePreset = currentSettings.ThemePreset;
        if (_themePreset == ThemePreset.Custom)
        {
            _backgroundHex = currentSettings.BackgroundHex;
            _foregroundHex = currentSettings.ForegroundHex;
            _accentHex = currentSettings.AccentHex;
        }
        else
        {
            var (bg, fg, accent) = _themeService.GetPresetColors(_themePreset);
            _backgroundHex = bg;
            _foregroundHex = fg;
            _accentHex = accent;
        }

        _backgroundSwatchBrush = CreateSwatchBrush(_backgroundHex, "#17181E");
        _foregroundSwatchBrush = CreateSwatchBrush(_foregroundHex, "#F3F4F6");
        _accentSwatchBrush = CreateSwatchBrush(_accentHex, "#FF6B35");
    }

    [ObservableProperty]
    private string _backupRootPath;

    [ObservableProperty]
    private CompressionLevel _compressionLevel;

    public IReadOnlyList<CompressionLevel> CompressionLevels { get; } =
    [
        CompressionLevel.Fastest,
        CompressionLevel.Optimal,
        CompressionLevel.NoCompression
    ];

    [ObservableProperty]
    private bool _checkRunningProcesses;

    [ObservableProperty]
    private UiLayoutMode _layoutMode;

    public IReadOnlyList<UiLayoutMode> LayoutModes { get; } =
    [
        UiLayoutMode.MasterDetail,
        UiLayoutMode.CardGrid
    ];

    [ObservableProperty]
    private ThemePreset _themePreset;

    public IReadOnlyList<ThemePreset> ThemePresets { get; } =
    [
        ThemePreset.EmberDark,
        ThemePreset.ObsidianBlue,
        ThemePreset.RoseSlate,
        ThemePreset.EmeraldNight,
        ThemePreset.Custom
    ];

    [ObservableProperty]
    private string _backgroundHex;

    [ObservableProperty]
    private string _foregroundHex;

    [ObservableProperty]
    private string _accentHex;

    [ObservableProperty]
    private IBrush _backgroundSwatchBrush;

    [ObservableProperty]
    private IBrush _foregroundSwatchBrush;

    [ObservableProperty]
    private IBrush _accentSwatchBrush;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastManifestUpdatedText))]
    private DateTimeOffset? _lastManifestUpdatedUtc;

    public string LastManifestUpdatedText => LastManifestUpdatedUtc is null
        ? "Bundled offline manifest"
        : $"Updated {LastManifestUpdatedUtc.Value.ToLocalTime().ToString("MMM d, yyyy · HH:mm", CultureInfo.InvariantCulture)}";

    [ObservableProperty]
    private bool _isUpdatingManifest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasManifestStatus))]
    private string? _manifestStatusMessage;

    public bool HasManifestStatus => !string.IsNullOrWhiteSpace(ManifestStatusMessage);

    [ObservableProperty]
    private bool _isManifestStatusError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationError))]
    private string? _validationError;

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public event Action<AppSettings?>? CloseRequested;

    partial void OnThemePresetChanged(ThemePreset value)
    {
        if (_suppressPresetSync || value == ThemePreset.Custom)
        {
            return;
        }

        ApplyPresetToFields(value);
    }

    partial void OnBackgroundHexChanged(string value)
    {
        HandleHexEdited(value, b => BackgroundSwatchBrush = b);
    }

    partial void OnForegroundHexChanged(string value)
    {
        HandleHexEdited(value, b => ForegroundSwatchBrush = b);
    }

    partial void OnAccentHexChanged(string value)
    {
        HandleHexEdited(value, b => AccentSwatchBrush = b);
    }

    [RelayCommand]
    private void ResetThemeToPreset()
    {
        var target = ThemePreset == ThemePreset.Custom ? ThemePreset.EmberDark : ThemePreset;
        ApplyPresetToFields(target);
    }

    [RelayCommand]
    private async Task BrowseBackupRootAsync()
    {
        var picked = await _pickFolderAsync("Select Backup Root Folder", BackupRootPath);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            BackupRootPath = picked;
        }
    }

    [RelayCommand]
    private async Task UpdateManifestAsync()
    {
        if (IsUpdatingManifest)
        {
            return;
        }

        IsUpdatingManifest = true;
        ManifestStatusMessage = null;
        IsManifestStatusError = false;

        try
        {
            var result = await _updateManifestAsync(BuildDraftSettings());
            if (result.Succeeded)
            {
                LastManifestUpdatedUtc = result.UpdatedAtUtc ?? DateTimeOffset.UtcNow;
                ManifestStatusMessage = $"Manifest updated ({result.GameCount} games).";
                IsManifestStatusError = false;
            }
            else
            {
                ManifestStatusMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? "Could not update manifest. Check your connection and try again."
                    : $"Manifest update failed: {result.ErrorMessage}";
                IsManifestStatusError = true;
            }
        }
        catch (Exception ex)
        {
            ManifestStatusMessage = $"Manifest update failed: {ex.Message}";
            IsManifestStatusError = true;
        }
        finally
        {
            IsUpdatingManifest = false;
        }
    }

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(BackupRootPath))
        {
            ValidationError = "Choose a backup root folder.";
            return;
        }

        ValidationError = null;
        CloseRequested?.Invoke(BuildDraftSettings());
    }

    [RelayCommand]
    private void Cancel()
    {
        _themeService.ApplyTheme(_baseSettings);
        CloseRequested?.Invoke(null);
    }

    private void ApplyPresetToFields(ThemePreset preset)
    {
        _suppressPresetSync = true;
        try
        {
            ThemePreset = preset;
            var (bg, fg, accent) = _themeService.GetPresetColors(preset);
            BackgroundHex = bg;
            ForegroundHex = fg;
            AccentHex = accent;
            BackgroundSwatchBrush = CreateSwatchBrush(bg, "#17181E");
            ForegroundSwatchBrush = CreateSwatchBrush(fg, "#F3F4F6");
            AccentSwatchBrush = CreateSwatchBrush(accent, "#FF6B35");
            _themeService.ApplyColors(bg, fg, accent);
        }
        finally
        {
            _suppressPresetSync = false;
        }
    }

    private void HandleHexEdited(string value, Action<IBrush> updateSwatch)
    {
        if (_suppressPresetSync)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(value) && Color.TryParse(value.Trim(), out var parsed))
        {
            updateSwatch(new SolidColorBrush(parsed));
            _suppressPresetSync = true;
            try
            {
                ThemePreset = ThemePreset.Custom;
            }
            finally
            {
                _suppressPresetSync = false;
            }

            _themeService.ApplyColors(BackgroundHex, ForegroundHex, AccentHex);
        }
    }

    private static IBrush CreateSwatchBrush(string hex, string fallbackHex)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex.Trim(), out var parsed))
        {
            return new SolidColorBrush(parsed);
        }

        return new SolidColorBrush(Color.Parse(fallbackHex));
    }

    private AppSettings BuildDraftSettings() =>
        _baseSettings with
        {
            BackupRootPath = BackupRootPath.Trim(),
            CompressionLevel = CompressionLevel,
            CheckRunningProcesses = CheckRunningProcesses,
            LayoutMode = LayoutMode,
            LastManifestUpdatedUtc = LastManifestUpdatedUtc,
            ThemePreset = ThemePreset,
            BackgroundHex = BackgroundHex.Trim(),
            ForegroundHex = ForegroundHex.Trim(),
            AccentHex = AccentHex.Trim()
        };
}
