using System.Globalization;
using System.IO.Compression;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _baseSettings;
    private readonly Func<string, string?, Task<string?>> _pickFolderAsync;
    private readonly Func<AppSettings, Task<ManifestUpdateResult>> _updateManifestAsync;

    public SettingsViewModel(
        AppSettings currentSettings,
        Func<string, string?, Task<string?>> pickFolderAsync,
        Func<AppSettings, Task<ManifestUpdateResult>> updateManifestAsync)
    {
        _baseSettings = currentSettings ?? throw new ArgumentNullException(nameof(currentSettings));
        _pickFolderAsync = pickFolderAsync ?? throw new ArgumentNullException(nameof(pickFolderAsync));
        _updateManifestAsync = updateManifestAsync ?? throw new ArgumentNullException(nameof(updateManifestAsync));

        _backupRootPath = currentSettings.BackupRootPath;
        _compressionLevel = currentSettings.CompressionLevel;
        _checkRunningProcesses = currentSettings.CheckRunningProcesses;
        _layoutMode = currentSettings.LayoutMode;
        _lastManifestUpdatedUtc = currentSettings.LastManifestUpdatedUtc;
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
        CloseRequested?.Invoke(null);
    }

    private AppSettings BuildDraftSettings() =>
        _baseSettings with
        {
            BackupRootPath = BackupRootPath.Trim(),
            CompressionLevel = CompressionLevel,
            CheckRunningProcesses = CheckRunningProcesses,
            LayoutMode = LayoutMode,
            LastManifestUpdatedUtc = LastManifestUpdatedUtc
        };
}
