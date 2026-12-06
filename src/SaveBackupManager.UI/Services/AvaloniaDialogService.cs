using Avalonia.Controls;
using Avalonia.Platform.Storage;
using SaveBackupManager.Core.Models;
using SaveBackupManager.UI.ViewModels;
using SaveBackupManager.UI.Views.Dialogs;

namespace SaveBackupManager.UI.Services;

public sealed class AvaloniaDialogService : IDialogService
{
    private readonly Func<Window?> _ownerProvider;
    private readonly IThemeService _themeService;
    private readonly Stack<Window> _activeOwners = new();

    public AvaloniaDialogService(Func<Window?> ownerProvider, IThemeService themeService)
    {
        _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
    }

    private Window? GetActiveOwner() =>
        _activeOwners.Count > 0 ? _activeOwners.Peek() : _ownerProvider();

    public async Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        bool isDestructive = false)
    {
        var owner = GetActiveOwner();
        if (owner is null)
        {
            return false;
        }

        var vm = new ConfirmDialogViewModel(title, message, confirmLabel, cancelLabel, isDestructive);
        var dialog = new ConfirmDialog
        {
            DataContext = vm
        };

        _activeOwners.Push(dialog);
        try
        {
            return await dialog.ShowDialog<bool>(owner);
        }
        finally
        {
            _activeOwners.Pop();
        }
    }

    public async Task ShowLockWarningAsync(string operationName, LockCheckResult lockResult)
    {
        ArgumentNullException.ThrowIfNull(lockResult);

        var owner = GetActiveOwner();
        if (owner is null)
        {
            return;
        }

        var vm = new LockWarningDialogViewModel(operationName, lockResult);
        var dialog = new LockWarningDialog
        {
            DataContext = vm
        };

        _activeOwners.Push(dialog);
        try
        {
            await dialog.ShowDialog(owner);
        }
        finally
        {
            _activeOwners.Pop();
        }
    }

    public async Task<GameEditorResult> ShowGameEditorAsync(
        GameEntry? existingGame,
        IReadOnlyCollection<string> existingGameIds)
    {
        ArgumentNullException.ThrowIfNull(existingGameIds);

        var owner = GetActiveOwner();
        if (owner is null)
        {
            return new GameEditorResult(GameEditorOutcome.Cancelled, null);
        }

        GameEditorDialog? dialog = null;
        var vm = new GameEditorDialogViewModel(
            existingGame,
            existingGameIds,
            this,
            (title, startPath) => PickFolderAsync(dialog!, title, startPath),
            (title, startPath) => PickImageFileAsync(dialog!, title, startPath));

        dialog = new GameEditorDialog
        {
            DataContext = vm
        };

        _activeOwners.Push(dialog);
        try
        {
            return await dialog.ShowDialog<GameEditorResult?>(owner)
                ?? new GameEditorResult(GameEditorOutcome.Cancelled, null);
        }
        finally
        {
            _activeOwners.Pop();
        }
    }

    public async Task<AppSettings?> ShowSettingsAsync(
        AppSettings currentSettings,
        Func<AppSettings, Task<ManifestUpdateResult>> updateManifestAsync)
    {
        ArgumentNullException.ThrowIfNull(currentSettings);
        ArgumentNullException.ThrowIfNull(updateManifestAsync);

        var owner = GetActiveOwner();
        if (owner is null)
        {
            return null;
        }

        SettingsDialog? dialog = null;
        var vm = new SettingsViewModel(
            currentSettings,
            (title, startPath) => PickFolderAsync(dialog!, title, startPath),
            updateManifestAsync,
            _themeService);

        dialog = new SettingsDialog
        {
            DataContext = vm
        };

        _activeOwners.Push(dialog);
        try
        {
            var result = await dialog.ShowDialog<AppSettings?>(owner);
            if (result is null)
            {
                _themeService.ApplyTheme(currentSettings);
            }

            return result;
        }
        finally
        {
            _activeOwners.Pop();
        }
    }

    private static async Task<string?> PickFolderAsync(
        Window owner,
        string title,
        string? suggestedStartPath)
    {
        IStorageFolder? suggestedLocation = null;
        if (!string.IsNullOrWhiteSpace(suggestedStartPath))
        {
            var candidateDir = File.Exists(suggestedStartPath)
                ? Path.GetDirectoryName(suggestedStartPath)
                : suggestedStartPath;

            if (!string.IsNullOrWhiteSpace(candidateDir) && Directory.Exists(candidateDir))
            {
                try
                {
                    suggestedLocation = await owner.StorageProvider.TryGetFolderFromPathAsync(candidateDir);
                }
                catch
                {
                    suggestedLocation = null;
                }
            }
        }

        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = suggestedLocation
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private static async Task<string?> PickImageFileAsync(
        Window owner,
        string title,
        string? suggestedStartPath)
    {
        IStorageFolder? suggestedLocation = null;
        if (!string.IsNullOrWhiteSpace(suggestedStartPath))
        {
            var candidateDir = File.Exists(suggestedStartPath)
                ? Path.GetDirectoryName(suggestedStartPath)
                : suggestedStartPath;

            if (!string.IsNullOrWhiteSpace(candidateDir) && Directory.Exists(candidateDir))
            {
                try
                {
                    suggestedLocation = await owner.StorageProvider.TryGetFolderFromPathAsync(candidateDir);
                }
                catch
                {
                    suggestedLocation = null;
                }
            }
        }

        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = suggestedLocation,
            FileTypeFilter =
            [
                new FilePickerFileType("Image Files")
                {
                    Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp"]
                }
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
