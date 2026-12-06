using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Services;
using SaveBackupManager.UI.Services;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class GameEditorDialogViewModel : ObservableObject
{
    private readonly GameEntry? _existingGame;
    private readonly HashSet<string> _existingGameIds;
    private readonly IDialogService _dialogService;
    private readonly Func<string, string?, Task<string?>> _pickFolderAsync;
    private readonly Func<string, string?, Task<string?>> _pickImageFileAsync;

    public GameEditorDialogViewModel(
        GameEntry? existingGame,
        IReadOnlyCollection<string> existingGameIds,
        IDialogService dialogService,
        Func<string, string?, Task<string?>> pickFolderAsync,
        Func<string, string?, Task<string?>>? pickImageFileAsync = null)
    {
        _existingGame = existingGame;
        _existingGameIds = new HashSet<string>(
            existingGameIds ?? throw new ArgumentNullException(nameof(existingGameIds)),
            StringComparer.OrdinalIgnoreCase);
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _pickFolderAsync = pickFolderAsync ?? throw new ArgumentNullException(nameof(pickFolderAsync));
        _pickImageFileAsync = pickImageFileAsync ?? ((_, _) => Task.FromResult<string?>(null));

        _name = existingGame?.Name ?? string.Empty;
        _processNamesText = existingGame is not null
            ? string.Join(", ", existingGame.ProcessNames)
            : string.Empty;
        _customCoverPath = existingGame?.CustomCoverPath ?? string.Empty;

        if (existingGame is not null && existingGame.SavePaths.Count > 0)
        {
            foreach (var path in existingGame.SavePaths)
            {
                SavePathRows.Add(new EditablePathRowViewModel(path));
            }
        }
        else
        {
            SavePathRows.Add(new EditablePathRowViewModel());
        }
    }

    public bool IsEditMode => _existingGame is not null;
    public string DialogTitle => IsEditMode ? "Edit Game" : "Add Custom Game";
    public string SaveButtonLabel => IsEditMode ? "Save Changes" : "Add Game";

    [ObservableProperty]
    private string _name;

    public ObservableCollection<EditablePathRowViewModel> SavePathRows { get; } = [];

    [ObservableProperty]
    private string _processNamesText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomCover))]
    private string _customCoverPath;

    public bool HasCustomCover => !string.IsNullOrWhiteSpace(CustomCoverPath);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationError))]
    private string? _validationError;

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public event Action<GameEditorResult>? CloseRequested;

    [RelayCommand]
    private void AddPathRow()
    {
        SavePathRows.Add(new EditablePathRowViewModel());
    }

    [RelayCommand]
    private void RemovePathRow(EditablePathRowViewModel? row)
    {
        if (row is not null)
        {
            SavePathRows.Remove(row);
        }

        if (SavePathRows.Count == 0)
        {
            SavePathRows.Add(new EditablePathRowViewModel());
        }
    }

    [RelayCommand]
    private async Task BrowsePathAsync(EditablePathRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        var picked = await _pickFolderAsync("Select Save Folder", row.Path);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            row.Path = picked;
        }
    }

    [RelayCommand]
    private async Task BrowseCoverAsync()
    {
        var picked = await _pickImageFileAsync("Select Cover Image", CustomCoverPath);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            CustomCoverPath = picked;
        }
    }

    [RelayCommand]
    private void ClearCover()
    {
        CustomCoverPath = string.Empty;
    }

    [RelayCommand]
    private void Save()
    {
        var trimmedName = Name.Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            ValidationError = "Enter a game name.";
            return;
        }

        var paths = SavePathRows
            .Select(r => r.Path.Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (paths.Count == 0)
        {
            ValidationError = "Add at least one save folder path.";
            return;
        }

        var processes = ProcessNamesText
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(ProcessLockChecker.NormalizeProcessName)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        ValidationError = null;

        var trimmedCover = string.IsNullOrWhiteSpace(CustomCoverPath)
            ? null
            : CustomCoverPath.Trim();

        GameEntry entry;
        if (_existingGame is null)
        {
            var uniqueId = GenerateUniqueSlug(trimmedName);
            entry = new GameEntry
            {
                Id = uniqueId,
                Name = trimmedName,
                SavePaths = paths,
                ProcessNames = processes,
                ActiveProfile = "Default",
                Profiles = ["Default"],
                IsCustomGame = true,
                IsUserCustomized = true,
                CustomCoverPath = trimmedCover
            };
        }
        else
        {
            var pathsChanged = !paths.SequenceEqual(_existingGame.SavePaths, StringComparer.OrdinalIgnoreCase);
            var processesChanged = !processes.SequenceEqual(_existingGame.ProcessNames, StringComparer.OrdinalIgnoreCase);

            entry = _existingGame with
            {
                Name = trimmedName,
                SavePaths = paths,
                ProcessNames = processes,
                IsUserCustomized = _existingGame.IsUserCustomized || pathsChanged || processesChanged,
                CustomCoverPath = trimmedCover
            };
        }

        CloseRequested?.Invoke(new GameEditorResult(GameEditorOutcome.Saved, entry));
    }

    [RelayCommand]
    private async Task RemoveGameAsync()
    {
        if (_existingGame is null)
        {
            return;
        }

        var confirmed = await _dialogService.ShowConfirmAsync(
            "Remove Game",
            $"Remove '{_existingGame.Name}' from your library?\n\nThis only removes the game from SaveBackupManager. Your .zip backups on disk will remain untouched.",
            confirmLabel: "Remove",
            cancelLabel: "Cancel",
            isDestructive: true);

        if (confirmed)
        {
            CloseRequested?.Invoke(new GameEditorResult(GameEditorOutcome.Removed, _existingGame));
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseRequested?.Invoke(new GameEditorResult(GameEditorOutcome.Cancelled, null));
    }

    private string GenerateUniqueSlug(string name)
    {
        var baseSlug = PathSanitizer.CreateSlug(name);
        if (!_existingGameIds.Contains(baseSlug))
        {
            return baseSlug;
        }

        var suffix = 2;
        while (true)
        {
            var candidate = $"{baseSlug}-{suffix}";
            if (!_existingGameIds.Contains(candidate))
            {
                return candidate;
            }

            suffix++;
        }
    }
}
