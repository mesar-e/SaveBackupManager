using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Services;
using SaveBackupManager.UI.Services;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class GameDetailViewModel : ObservableObject
{
    private readonly IBackupEngine _backupEngine;
    private readonly IPathResolver _pathResolver;
    private readonly IProcessLockChecker _processLockChecker;
    private readonly IDialogService _dialogService;
    private readonly IFolderLauncher _folderLauncher;
    private readonly ICoverArtService _coverArtService;
    private readonly CoverBitmapCache _coverBitmapCache;
    private readonly Func<AppSettings> _getSettings;
    private readonly Func<GameEntry, Task> _saveGameAsync;
    private readonly Action<string, int, DateTimeOffset?> _onSnapshotsChanged;
    private readonly Action _onBackRequested;
    private readonly Action _onAddGameRequested;
    private readonly Action<GameEntry> _onEditGameRequested;

    private CancellationTokenSource? _loadCts;

    public GameDetailViewModel(
        IBackupEngine backupEngine,
        IPathResolver pathResolver,
        IProcessLockChecker processLockChecker,
        IDialogService dialogService,
        IFolderLauncher folderLauncher,
        ICoverArtService coverArtService,
        CoverBitmapCache coverBitmapCache,
        Func<AppSettings> getSettings,
        Func<GameEntry, Task> saveGameAsync,
        Action<string, int, DateTimeOffset?> onSnapshotsChanged,
        Action onBackRequested,
        Action onAddGameRequested,
        Action<GameEntry> onEditGameRequested)
    {
        _backupEngine = backupEngine ?? throw new ArgumentNullException(nameof(backupEngine));
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
        _processLockChecker = processLockChecker ?? throw new ArgumentNullException(nameof(processLockChecker));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _folderLauncher = folderLauncher ?? throw new ArgumentNullException(nameof(folderLauncher));
        _coverArtService = coverArtService ?? throw new ArgumentNullException(nameof(coverArtService));
        _coverBitmapCache = coverBitmapCache ?? throw new ArgumentNullException(nameof(coverBitmapCache));
        _getSettings = getSettings ?? throw new ArgumentNullException(nameof(getSettings));
        _saveGameAsync = saveGameAsync ?? throw new ArgumentNullException(nameof(saveGameAsync));
        _onSnapshotsChanged = onSnapshotsChanged ?? throw new ArgumentNullException(nameof(onSnapshotsChanged));
        _onBackRequested = onBackRequested ?? throw new ArgumentNullException(nameof(onBackRequested));
        _onAddGameRequested = onAddGameRequested ?? throw new ArgumentNullException(nameof(onAddGameRequested));
        _onEditGameRequested = onEditGameRequested ?? throw new ArgumentNullException(nameof(onEditGameRequested));

        Snapshots.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsSnapshotsEmpty));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGame))]
    [NotifyPropertyChangedFor(nameof(IsSnapshotsEmpty))]
    private GameEntry? _game;

    public bool HasGame => Game is not null;

    [ObservableProperty]
    private bool _showBackButton;

    [ObservableProperty]
    private bool _isLibraryEmpty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCover))]
    private Bitmap? _coverBitmap;

    public bool HasCover => CoverBitmap is not null;

    public ObservableCollection<string> ResolvedSavePaths { get; } = [];

    [ObservableProperty]
    private string _primarySavePath = "No save path configured";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExtraSavePaths))]
    [NotifyPropertyChangedFor(nameof(ExtraSavePathsText))]
    private int _extraSavePathCount;

    public bool HasExtraSavePaths => ExtraSavePathCount > 0;
    public string ExtraSavePathsText => $"+{ExtraSavePathCount} more";

    [ObservableProperty]
    private string _allSavePathsTooltip = string.Empty;

    public ObservableCollection<ProfileChipViewModel> Profiles { get; } = [];

    [ObservableProperty]
    private bool _isAddingProfile;

    [ObservableProperty]
    private string _newProfileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfileError))]
    private string? _profileError;

    public bool HasProfileError => !string.IsNullOrWhiteSpace(ProfileError);

    [ObservableProperty]
    private string _backupNote = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSnapshotsEmpty))]
    private bool _isLoadingSnapshots;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string? _progressText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInlineNotice))]
    private string? _inlineNoticeText;

    public bool HasInlineNotice => !string.IsNullOrWhiteSpace(InlineNoticeText);

    [ObservableProperty]
    private bool _isNoticeError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoticeActionFolder))]
    private string? _noticeActionFolderPath;

    public bool HasNoticeActionFolder => !string.IsNullOrWhiteSpace(NoticeActionFolderPath);

    public ObservableCollection<SnapshotItemViewModel> Snapshots { get; } = [];

    public bool IsSnapshotsEmpty => HasGame && !IsLoadingSnapshots && Snapshots.Count == 0;

    public async Task LoadGameAsync(GameEntry? game)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        var previousId = Game?.Id;
        DismissNotice();
        CancelAddProfile();

        if (!string.Equals(previousId, game?.Id, StringComparison.OrdinalIgnoreCase))
        {
            BackupNote = string.Empty;
            CoverBitmap = null;
        }

        Game = game;
        ResolvedSavePaths.Clear();
        Profiles.Clear();
        Snapshots.Clear();

        if (game is null)
        {
            CoverBitmap = null;
            PrimarySavePath = "No save path configured";
            ExtraSavePathCount = 0;
            AllSavePathsTooltip = string.Empty;
            return;
        }

        _ = LoadCoverArtAsync(game, ct);

        var resolved = _pathResolver.ResolvePaths(game.SavePaths);
        var displayPaths = resolved.Count > 0 ? resolved : game.SavePaths;

        foreach (var path in displayPaths)
        {
            ResolvedSavePaths.Add(path);
        }

        PrimarySavePath = displayPaths.FirstOrDefault() ?? "No save path configured";
        ExtraSavePathCount = Math.Max(0, displayPaths.Count - 1);
        AllSavePathsTooltip = string.Join(Environment.NewLine, displayPaths);

        var profileNames = game.Profiles.Count > 0 ? game.Profiles : ["Default"];
        foreach (var profile in profileNames)
        {
            Profiles.Add(new ProfileChipViewModel(
                profile,
                string.Equals(profile, game.ActiveProfile, StringComparison.OrdinalIgnoreCase)));
        }

        await ReloadSnapshotsAsync(game, ct);
    }

    [RelayCommand]
    private void Back() => _onBackRequested();

    [RelayCommand]
    private void RequestAddGame() => _onAddGameRequested();

    [RelayCommand]
    private void EditGame()
    {
        if (Game is not null)
        {
            _onEditGameRequested(Game);
        }
    }

    [RelayCommand]
    private void OpenSaveFolder()
    {
        var existing = ResolvedSavePaths.FirstOrDefault(p => Directory.Exists(p) || File.Exists(p));
        if (existing is null)
        {
            ShowNotice("Save folder does not exist on disk yet.", isError: true);
            return;
        }

        if (!_folderLauncher.OpenFolder(existing))
        {
            ShowNotice("Could not open save folder in Explorer.", isError: true);
        }
    }

    [RelayCommand]
    private async Task SelectProfileAsync(ProfileChipViewModel? chip)
    {
        if (Game is null || chip is null || IsBusy)
        {
            return;
        }

        if (string.Equals(Game.ActiveProfile, chip.Name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        DismissNotice();
        var updatedGame = Game with { ActiveProfile = chip.Name };
        Game = updatedGame;

        foreach (var profileChip in Profiles)
        {
            profileChip.IsActive = string.Equals(profileChip.Name, chip.Name, StringComparison.OrdinalIgnoreCase);
        }

        await _saveGameAsync(updatedGame);
        await ReloadSnapshotsAsync(updatedGame, CancellationToken.None);
        _onSnapshotsChanged(
            updatedGame.Id,
            Snapshots.Count,
            Snapshots.FirstOrDefault()?.Info.Metadata.CreatedAtUtc);
    }

    [RelayCommand]
    private void BeginAddProfile()
    {
        ProfileError = null;
        NewProfileName = string.Empty;
        IsAddingProfile = true;
    }

    [RelayCommand]
    private void CancelAddProfile()
    {
        IsAddingProfile = false;
        NewProfileName = string.Empty;
        ProfileError = null;
    }

    [RelayCommand]
    private async Task ConfirmAddProfileAsync()
    {
        if (Game is null || IsBusy)
        {
            return;
        }

        var sanitized = PathSanitizer.SanitizeSegment(NewProfileName, string.Empty);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            ProfileError = "Enter a valid profile name.";
            return;
        }

        if (Game.Profiles.Any(p => string.Equals(p, sanitized, StringComparison.OrdinalIgnoreCase)))
        {
            ProfileError = $"Profile '{sanitized}' already exists.";
            return;
        }

        DismissNotice();
        var updatedProfiles = Game.Profiles.ToList();
        if (!updatedProfiles.Contains("Default", StringComparer.OrdinalIgnoreCase))
        {
            updatedProfiles.Insert(0, "Default");
        }
        updatedProfiles.Add(sanitized);

        var updatedGame = Game with
        {
            Profiles = updatedProfiles,
            ActiveProfile = sanitized
        };

        Game = updatedGame;
        Profiles.Clear();
        foreach (var profile in updatedProfiles)
        {
            Profiles.Add(new ProfileChipViewModel(
                profile,
                string.Equals(profile, sanitized, StringComparison.OrdinalIgnoreCase)));
        }

        CancelAddProfile();
        await _saveGameAsync(updatedGame);
        await ReloadSnapshotsAsync(updatedGame, CancellationToken.None);
        _onSnapshotsChanged(
            updatedGame.Id,
            Snapshots.Count,
            Snapshots.FirstOrDefault()?.Info.Metadata.CreatedAtUtc);
    }

    [RelayCommand]
    public async Task BackupNowAsync()
    {
        if (Game is null || IsBusy)
        {
            return;
        }

        DismissNotice();
        var targetGame = Game;
        var settings = _getSettings();

        IsBusy = true;
        IsProgressIndeterminate = true;
        ProgressPercent = 0;
        ProgressText = "Checking save files...";

        try
        {
            var precheck = await _backupEngine.PrecheckBackupAsync(
                targetGame,
                targetGame.ActiveProfile,
                settings);

            switch (precheck.Status)
            {
                case BackupPrecheckStatus.SourceNotFound:
                    ShowNotice("Save folder not found on disk.", isError: true);
                    return;

                case BackupPrecheckStatus.BlockedByLock:
                    IsBusy = false;
                    await _dialogService.ShowLockWarningAsync(
                        "Back Up",
                        precheck.LockCheck ?? LockCheckResult.Clear);
                    return;

                case BackupPrecheckStatus.DuplicateDetected:
                    var confirmDuplicate = await _dialogService.ShowConfirmAsync(
                        "No Changes Detected",
                        "Nothing has changed since your last backup. Do you still want to create a new backup?",
                        confirmLabel: "Back Up Anyway",
                        cancelLabel: "Cancel");

                    if (!confirmDuplicate)
                    {
                        return;
                    }
                    break;

                case BackupPrecheckStatus.Ready:
                    break;
            }

            ProgressText = "Creating backup...";
            var progress = new Progress<TransferProgress>(ReportProgress);
            var result = await _backupEngine.CreateBackupAsync(
                targetGame,
                targetGame.ActiveProfile,
                settings,
                note: BackupNote,
                isPreRestore: false,
                progress: progress);

            if (result.Succeeded)
            {
                BackupNote = string.Empty;
                await ReloadSnapshotsAsync(targetGame, CancellationToken.None);
                _onSnapshotsChanged(
                    targetGame.Id,
                    Snapshots.Count,
                    Snapshots.FirstOrDefault()?.Info.Metadata.CreatedAtUtc);
                ShowNotice("Backup created.", isError: false);
            }
            else
            {
                ShowNotice(result.ErrorMessage ?? "Backup failed.", isError: true);
            }
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
            ProgressPercent = 0;
            ProgressText = null;
        }
    }

    [RelayCommand]
    private async Task RestoreSnapshotAsync(SnapshotItemViewModel? item)
    {
        if (Game is null || item is null || IsBusy)
        {
            return;
        }

        DismissNotice();
        var confirm = await _dialogService.ShowConfirmAsync(
            "Restore Snapshot",
            "This will clean-replace your live save files with this snapshot. If live save files exist, an automatic pre-restore backup will be created first.",
            confirmLabel: "Restore",
            cancelLabel: "Cancel");

        if (!confirm)
        {
            return;
        }

        var targetGame = Game;
        var settings = _getSettings();

        IsBusy = true;
        IsProgressIndeterminate = true;
        ProgressPercent = 0;
        ProgressText = "Checking locks...";

        try
        {
            var resolvedPaths = _pathResolver.ResolvePaths(targetGame.SavePaths);
            var lockCheck = await _processLockChecker.CheckAsync(
                settings.CheckRunningProcesses ? targetGame.ProcessNames : [],
                resolvedPaths,
                requireWriteAccess: true);

            if (lockCheck.IsBlocked)
            {
                IsBusy = false;
                await _dialogService.ShowLockWarningAsync("Restore", lockCheck);
                return;
            }

            ProgressText = "Restoring snapshot...";
            var progress = new Progress<TransferProgress>(ReportProgress);
            var result = await _backupEngine.RestoreSnapshotAsync(
                targetGame,
                item.Info,
                settings,
                progress);

            await ReloadSnapshotsAsync(targetGame, CancellationToken.None);
            _onSnapshotsChanged(
                targetGame.Id,
                Snapshots.Count,
                Snapshots.FirstOrDefault()?.Info.Metadata.CreatedAtUtc);

            if (result.Succeeded)
            {
                var message = result.PreRestoreSnapshot is not null
                    ? "Snapshot restored (pre-restore backup saved)."
                    : "Snapshot restored.";
                ShowNotice(message, isError: false, actionFolderPath: result.RestoredOutputPath);
            }
            else
            {
                ShowNotice(result.ErrorMessage ?? "Restore failed.", isError: true);
            }
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
            ProgressPercent = 0;
            ProgressText = null;
        }
    }

    [RelayCommand]
    private async Task TestRestoreSnapshotAsync(SnapshotItemViewModel? item)
    {
        if (Game is null || item is null || IsBusy)
        {
            return;
        }

        DismissNotice();
        var targetGame = Game;
        var settings = _getSettings();
        var sandboxRoot = Path.Combine(settings.BackupRootPath, "_SandboxRestore");

        IsBusy = true;
        IsProgressIndeterminate = true;
        ProgressPercent = 0;
        ProgressText = "Extracting test restore...";

        try
        {
            var progress = new Progress<TransferProgress>(ReportProgress);
            var result = await _backupEngine.RestoreToSandboxAsync(
                targetGame,
                item.Info,
                sandboxRoot,
                progress);

            if (result.Succeeded)
            {
                ShowNotice(
                    "Test restore extracted to sandbox.",
                    isError: false,
                    actionFolderPath: result.RestoredOutputPath);
            }
            else
            {
                ShowNotice(result.ErrorMessage ?? "Test restore failed.", isError: true);
            }
        }
        finally
        {
            IsBusy = false;
            IsProgressIndeterminate = false;
            ProgressPercent = 0;
            ProgressText = null;
        }
    }

    [RelayCommand]
    private async Task DeleteSnapshotAsync(SnapshotItemViewModel? item)
    {
        if (Game is null || item is null || IsBusy)
        {
            return;
        }

        DismissNotice();
        var confirm = await _dialogService.ShowConfirmAsync(
            "Delete Snapshot",
            "Permanently delete this backup ZIP? This cannot be undone.",
            confirmLabel: "Delete",
            cancelLabel: "Cancel",
            isDestructive: true);

        if (!confirm)
        {
            return;
        }

        var targetGame = Game;
        IsBusy = true;
        try
        {
            await _backupEngine.DeleteSnapshotAsync(item.Info);
            await ReloadSnapshotsAsync(targetGame, CancellationToken.None);
            _onSnapshotsChanged(
                targetGame.Id,
                Snapshots.Count,
                Snapshots.FirstOrDefault()?.Info.Metadata.CreatedAtUtc);
            ShowNotice("Snapshot deleted.", isError: false);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void BeginEditSnapshotNote(SnapshotItemViewModel? item)
    {
        item?.BeginEditNote();
    }

    [RelayCommand]
    private void CancelEditSnapshotNote(SnapshotItemViewModel? item)
    {
        item?.CancelEditNote();
    }

    [RelayCommand]
    private async Task SaveSnapshotNoteAsync(SnapshotItemViewModel? item)
    {
        if (item is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var updated = await _backupEngine.UpdateSnapshotNoteAsync(item.Info, item.EditingNoteText);
            item.ApplyUpdatedInfo(updated);
        }
        catch (Exception ex)
        {
            ShowNotice($"Could not update note: {ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenNoticeFolder()
    {
        if (string.IsNullOrWhiteSpace(NoticeActionFolderPath))
        {
            return;
        }

        if (!_folderLauncher.OpenFolder(NoticeActionFolderPath))
        {
            ShowNotice("Could not open folder in Explorer.", isError: true);
        }
    }

    [RelayCommand]
    private void DismissNotice()
    {
        InlineNoticeText = null;
        IsNoticeError = false;
        NoticeActionFolderPath = null;
    }

    private async Task ReloadSnapshotsAsync(GameEntry game, CancellationToken ct)
    {
        IsLoadingSnapshots = true;
        try
        {
            var settings = _getSettings();
            var list = await _backupEngine.ListSnapshotsAsync(game, game.ActiveProfile, settings, ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            Snapshots.Clear();
            foreach (var snapshot in list)
            {
                Snapshots.Add(new SnapshotItemViewModel(snapshot));
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer game selection.
        }
        finally
        {
            IsLoadingSnapshots = false;
            OnPropertyChanged(nameof(IsSnapshotsEmpty));
        }
    }

    private void ReportProgress(TransferProgress transfer)
    {
        if (transfer.TotalBytes > 0)
        {
            IsProgressIndeterminate = false;
            ProgressPercent = Math.Clamp((double)transfer.ProcessedBytes / transfer.TotalBytes * 100.0, 0, 100);
        }
        else if (transfer.TotalFiles > 0)
        {
            IsProgressIndeterminate = false;
            ProgressPercent = Math.Clamp((double)transfer.ProcessedFiles / transfer.TotalFiles * 100.0, 0, 100);
        }
        else
        {
            IsProgressIndeterminate = true;
        }

        ProgressText = string.IsNullOrWhiteSpace(transfer.CurrentFile)
            ? $"{transfer.ProcessedFiles} / {transfer.TotalFiles} files"
            : $"{transfer.ProcessedFiles} / {transfer.TotalFiles} · {transfer.CurrentFile}";
    }

    private async Task LoadCoverArtAsync(GameEntry game, CancellationToken ct)
    {
        try
        {
            var path = await _coverArtService.ResolveCoverImagePathAsync(game, ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            var bitmap = await _coverBitmapCache.GetOrLoadAsync(path);
            if (!ct.IsCancellationRequested)
            {
                CoverBitmap = bitmap;
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer game selection.
        }
        catch
        {
            // Ignore non-fatal cover art errors.
        }
    }

    private void ShowNotice(string text, bool isError, string? actionFolderPath = null)
    {
        InlineNoticeText = text;
        IsNoticeError = isError;
        NoticeActionFolderPath = actionFolderPath;
    }
}
