using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;
using SaveBackupManager.UI.Services;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly ISettingsStore _settingsStore;
    private readonly IGameLibraryStore _gameLibraryStore;
    private readonly IGameDiscoveryService _discoveryService;
    private readonly IBackupEngine _backupEngine;
    private readonly IPathResolver _pathResolver;
    private readonly IDialogService _dialogService;
    private readonly IManifestRepository _manifestRepository;
    private readonly ICoverArtService _coverArtService;
    private readonly CoverBitmapCache _coverBitmapCache;
    private readonly IThemeService _themeService;

    private readonly List<GameListItemViewModel> _allGames = [];

    public MainWindowViewModel(
        ISettingsStore settingsStore,
        IGameLibraryStore gameLibraryStore,
        IGameDiscoveryService discoveryService,
        IBackupEngine backupEngine,
        IPathResolver pathResolver,
        IProcessLockChecker processLockChecker,
        IDialogService dialogService,
        IFolderLauncher folderLauncher,
        IManifestRepository manifestRepository,
        ICoverArtService coverArtService,
        CoverBitmapCache coverBitmapCache,
        IThemeService themeService)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _gameLibraryStore = gameLibraryStore ?? throw new ArgumentNullException(nameof(gameLibraryStore));
        _discoveryService = discoveryService ?? throw new ArgumentNullException(nameof(discoveryService));
        _backupEngine = backupEngine ?? throw new ArgumentNullException(nameof(backupEngine));
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _manifestRepository = manifestRepository ?? throw new ArgumentNullException(nameof(manifestRepository));
        _coverArtService = coverArtService ?? throw new ArgumentNullException(nameof(coverArtService));
        _coverBitmapCache = coverBitmapCache ?? throw new ArgumentNullException(nameof(coverBitmapCache));
        _themeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        ArgumentNullException.ThrowIfNull(processLockChecker);
        ArgumentNullException.ThrowIfNull(folderLauncher);

        Detail = new GameDetailViewModel(
            backupEngine,
            pathResolver,
            processLockChecker,
            dialogService,
            folderLauncher,
            coverArtService,
            coverBitmapCache,
            getSettings: () => CurrentSettings,
            saveGameAsync: SaveGameEntryAsync,
            onSnapshotsChanged: OnSnapshotsChanged,
            onBackRequested: BackToAllGames,
            onAddGameRequested: () => _ = AddGameAsync(),
            onEditGameRequested: game => _ = EditGameAsync(game));
    }

    public GameDetailViewModel Detail { get; }

    public ObservableCollection<GameListItemViewModel> FilteredGames { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGame))]
    private GameListItemViewModel? _selectedGame;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMasterDetailMode))]
    [NotifyPropertyChangedFor(nameof(IsCardGridOverviewVisible))]
    [NotifyPropertyChangedFor(nameof(IsCardGridDetailVisible))]
    [NotifyPropertyChangedFor(nameof(LayoutToggleTooltip))]
    private UiLayoutMode _layoutMode = UiLayoutMode.MasterDetail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCardGridOverviewVisible))]
    [NotifyPropertyChangedFor(nameof(IsCardGridDetailVisible))]
    private bool _isCardGridDetailOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibraryEmpty))]
    [NotifyPropertyChangedFor(nameof(IsSearchEmpty))]
    private bool _isLoading = true;

    [ObservableProperty]
    private bool _isRescanning;

    public AppSettings CurrentSettings { get; private set; } = new();

    public bool IsMasterDetailMode => LayoutMode == UiLayoutMode.MasterDetail;
    public bool IsCardGridOverviewVisible => LayoutMode == UiLayoutMode.CardGrid && !IsCardGridDetailOpen;
    public bool IsCardGridDetailVisible => LayoutMode == UiLayoutMode.CardGrid && IsCardGridDetailOpen;
    public bool IsLibraryEmpty => !IsLoading && _allGames.Count == 0;
    public bool IsSearchEmpty => !IsLoading && _allGames.Count > 0 && FilteredGames.Count == 0;
    public bool HasSelectedGame => SelectedGame is not null;
    public string LayoutToggleTooltip => IsMasterDetailMode ? "Switch to Card Grid" : "Switch to Sidebar View";

    partial void OnSearchQueryChanged(string value)
    {
        ApplyFilter();
    }

    partial void OnSelectedGameChanged(GameListItemViewModel? value)
    {
        _ = Detail.LoadGameAsync(value?.Game);
    }

    partial void OnLayoutModeChanged(UiLayoutMode value)
    {
        SyncDetailFlags();
    }

    partial void OnIsCardGridDetailOpenChanged(bool value)
    {
        SyncDetailFlags();
    }

    partial void OnIsLoadingChanged(bool value)
    {
        SyncDetailFlags();
    }

    [RelayCommand]
    public async Task InitializeAsync()
    {
        try
        {
            CurrentSettings = await _settingsStore.LoadAsync();
            _themeService.ApplyTheme(CurrentSettings);
            LayoutMode = CurrentSettings.LayoutMode;

            var existingGames = await _gameLibraryStore.LoadAsync();
            var merged = await _discoveryService.DiscoverAndMergeAsync(existingGames, CurrentSettings);
            await _gameLibraryStore.SaveAsync(merged);

            ReplaceGames(merged, preserveSelectedId: null);
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsLibraryEmpty));
            OnPropertyChanged(nameof(IsSearchEmpty));
            SyncDetailFlags();
        }

        _ = HydrateSnapshotSummariesAsync([.. _allGames], CurrentSettings);
        _ = HydrateCoverArtAsync([.. _allGames]);
    }

    [RelayCommand]
    private async Task RescanAsync()
    {
        if (IsRescanning)
        {
            return;
        }

        IsRescanning = true;
        try
        {
            var previousSelectedId = SelectedGame?.Id;
            var existing = _allGames.Count > 0
                ? _allGames.Select(g => g.Game).ToList()
                : (await _gameLibraryStore.LoadAsync()).ToList();

            var merged = await _discoveryService.DiscoverAndMergeAsync(existing, CurrentSettings);
            await _gameLibraryStore.SaveAsync(merged);

            ReplaceGames(merged, previousSelectedId);
            OnPropertyChanged(nameof(IsLibraryEmpty));
            OnPropertyChanged(nameof(IsSearchEmpty));
            SyncDetailFlags();

            _ = HydrateSnapshotSummariesAsync([.. _allGames], CurrentSettings);
            _ = HydrateCoverArtAsync([.. _allGames]);
        }
        finally
        {
            IsRescanning = false;
        }
    }

    [RelayCommand]
    private async Task ToggleLayoutModeAsync()
    {
        LayoutMode = LayoutMode == UiLayoutMode.MasterDetail
            ? UiLayoutMode.CardGrid
            : UiLayoutMode.MasterDetail;

        IsCardGridDetailOpen = false;
        if (IsMasterDetailMode)
        {
            SelectedGame ??= FilteredGames.FirstOrDefault();
        }

        SyncDetailFlags();
        CurrentSettings = CurrentSettings with { LayoutMode = LayoutMode };
        await _settingsStore.SaveAsync(CurrentSettings);
    }

    [RelayCommand]
    private void OpenGameCard(GameListItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedGame = item;
        IsCardGridDetailOpen = true;
    }

    [RelayCommand]
    private void BackToAllGames()
    {
        IsCardGridDetailOpen = false;
    }

    [RelayCommand]
    private async Task QuickBackupAsync(GameListItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedGame = item;
        if (LayoutMode == UiLayoutMode.CardGrid)
        {
            IsCardGridDetailOpen = true;
        }

        await Detail.LoadGameAsync(item.Game);
        await Detail.BackupNowCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task AddGameAsync()
    {
        var result = await _dialogService.ShowGameEditorAsync(
            existingGame: null,
            existingGameIds: _allGames.Select(g => g.Id).ToList());

        if (result.Outcome != GameEditorOutcome.Saved || result.Game is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(result.Game.CustomCoverPath))
        {
            _coverBitmapCache.Invalidate(result.Game.CustomCoverPath);
        }

        var item = new GameListItemViewModel(result.Game);
        _allGames.Add(item);
        SortAllGames();
        await _gameLibraryStore.SaveAsync(_allGames.Select(g => g.Game).ToList());

        ApplyFilter(result.Game.Id);
        await Detail.LoadGameAsync(result.Game);
        _ = HydrateSnapshotSummariesAsync([item], CurrentSettings);
        _ = HydrateCoverArtAsync([item]);
    }

    public async Task EditGameAsync(GameEntry game)
    {
        ArgumentNullException.ThrowIfNull(game);

        var result = await _dialogService.ShowGameEditorAsync(
            existingGame: game,
            existingGameIds: _allGames.Select(g => g.Id).ToList());

        if (result.Outcome == GameEditorOutcome.Saved && result.Game is not null)
        {
            var existingItem = _allGames.FirstOrDefault(
                g => string.Equals(g.Id, result.Game.Id, StringComparison.OrdinalIgnoreCase));

            if (existingItem is not null)
            {
                existingItem.UpdateGame(result.Game);
            }
            else
            {
                existingItem = new GameListItemViewModel(result.Game);
                _allGames.Add(existingItem);
            }

            _coverBitmapCache.Invalidate(game.CustomCoverPath);
            _coverBitmapCache.Invalidate(result.Game.CustomCoverPath);

            SortAllGames();
            await _gameLibraryStore.SaveAsync(_allGames.Select(g => g.Game).ToList());

            ApplyFilter(result.Game.Id);
            await Detail.LoadGameAsync(result.Game);
            _ = HydrateSnapshotSummariesAsync([existingItem], CurrentSettings);
            _ = HydrateCoverArtAsync([existingItem]);
        }
        else if (result.Outcome == GameEditorOutcome.Removed)
        {
            var targetId = result.Game?.Id ?? game.Id;
            _allGames.RemoveAll(g => string.Equals(g.Id, targetId, StringComparison.OrdinalIgnoreCase));

            if (SelectedGame is not null &&
                string.Equals(SelectedGame.Id, targetId, StringComparison.OrdinalIgnoreCase))
            {
                SelectedGame = null;
            }

            await _gameLibraryStore.SaveAsync(_allGames.Select(g => g.Game).ToList());
            IsCardGridDetailOpen = false;
            ApplyFilter(preferredId: null);
        }
    }

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        var updatedSettings = await _dialogService.ShowSettingsAsync(
            CurrentSettings,
            UpdateManifestAndRescanAsync);

        if (updatedSettings is null)
        {
            return;
        }

        if (CurrentSettings.LastManifestUpdatedUtc is not null &&
            (updatedSettings.LastManifestUpdatedUtc is null ||
             CurrentSettings.LastManifestUpdatedUtc > updatedSettings.LastManifestUpdatedUtc))
        {
            updatedSettings = updatedSettings with
            {
                LastManifestUpdatedUtc = CurrentSettings.LastManifestUpdatedUtc
            };
        }

        var backupRootChanged = !string.Equals(
            CurrentSettings.BackupRootPath,
            updatedSettings.BackupRootPath,
            StringComparison.OrdinalIgnoreCase);

        var layoutChanged = CurrentSettings.LayoutMode != updatedSettings.LayoutMode;

        CurrentSettings = updatedSettings;
        _themeService.ApplyTheme(CurrentSettings);
        LayoutMode = updatedSettings.LayoutMode;

        if (layoutChanged)
        {
            IsCardGridDetailOpen = false;
            if (IsMasterDetailMode)
            {
                SelectedGame ??= FilteredGames.FirstOrDefault();
            }
        }

        SyncDetailFlags();
        await _settingsStore.SaveAsync(CurrentSettings);

        if (backupRootChanged)
        {
            _ = HydrateSnapshotSummariesAsync([.. _allGames], CurrentSettings);
            await Detail.LoadGameAsync(SelectedGame?.Game);
        }
    }

    private async Task<ManifestUpdateResult> UpdateManifestAndRescanAsync(AppSettings draftSettings)
    {
        var result = await _manifestRepository.UpdateFromRemoteAsync(draftSettings, _settingsStore);
        if (result.Succeeded)
        {
            CurrentSettings = CurrentSettings with { LastManifestUpdatedUtc = result.UpdatedAtUtc };
            await RescanAsync();
        }

        return result;
    }

    private async Task SaveGameEntryAsync(GameEntry updated)
    {
        var existing = _allGames.FirstOrDefault(
            g => string.Equals(g.Id, updated.Id, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            existing.UpdateGame(updated);
        }
        else
        {
            _allGames.Add(new GameListItemViewModel(updated));
            SortAllGames();
            ApplyFilter(updated.Id);
        }

        await _gameLibraryStore.SaveAsync(_allGames.Select(g => g.Game).ToList());
    }

    private void OnSnapshotsChanged(string gameId, int snapshotCount, DateTimeOffset? latestUtc)
    {
        var item = _allGames.FirstOrDefault(
            g => string.Equals(g.Id, gameId, StringComparison.OrdinalIgnoreCase));
        item?.UpdateSnapshotSummary(snapshotCount, latestUtc);
    }

    private void SyncDetailFlags()
    {
        Detail.ShowBackButton = IsCardGridDetailVisible;
        Detail.IsLibraryEmpty = IsLibraryEmpty;
    }

    private void SortAllGames()
    {
        _allGames.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
    }

    private void ReplaceGames(IReadOnlyList<GameEntry> games, string? preserveSelectedId)
    {
        _allGames.Clear();
        foreach (var game in games)
        {
            var resolvedPaths = _pathResolver.ResolvePaths(game.SavePaths);
            var displayGame = resolvedPaths.Count > 0 && !game.IsCustomGame && !game.IsUserCustomized
                ? game with { SavePaths = resolvedPaths.ToList() }
                : game;
            _allGames.Add(new GameListItemViewModel(displayGame));
        }

        SortAllGames();
        ApplyFilter(preserveSelectedId);
    }

    private void ApplyFilter(string? preferredId = null)
    {
        var currentSelectedId = preferredId ?? SelectedGame?.Id;
        var query = SearchQuery.Trim();

        FilteredGames.Clear();
        foreach (var item in _allGames)
        {
            if (string.IsNullOrEmpty(query) ||
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredGames.Add(item);
            }
        }

        if (!string.IsNullOrEmpty(currentSelectedId))
        {
            SelectedGame = FilteredGames.FirstOrDefault(
                g => string.Equals(g.Id, currentSelectedId, StringComparison.OrdinalIgnoreCase));
        }

        if (IsMasterDetailMode && SelectedGame is null)
        {
            SelectedGame = FilteredGames.FirstOrDefault();
        }

        OnPropertyChanged(nameof(IsLibraryEmpty));
        OnPropertyChanged(nameof(IsSearchEmpty));
        SyncDetailFlags();
    }

    private async Task HydrateSnapshotSummariesAsync(
        IReadOnlyList<GameListItemViewModel> items,
        AppSettings settings)
    {
        foreach (var item in items)
        {
            try
            {
                var snapshots = await _backupEngine.ListSnapshotsAsync(
                    item.Game,
                    item.ActiveProfile,
                    settings);
                var latestUtc = snapshots.FirstOrDefault()?.Metadata.CreatedAtUtc;
                item.UpdateSnapshotSummary(snapshots.Count, latestUtc);
            }
            catch
            {
                // Ignore per-game summary hydration failures gracefully.
            }
        }
    }

    private async Task HydrateCoverArtAsync(IReadOnlyList<GameListItemViewModel> items)
    {
        foreach (var item in items)
        {
            try
            {
                var path = await _coverArtService.ResolveCoverImagePathAsync(item.Game);
                var bitmap = await _coverBitmapCache.GetOrLoadAsync(path);
                item.UpdateCover(bitmap);
            }
            catch
            {
                // Ignore per-game cover hydration errors gracefully.
            }
        }
    }
}
