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

    private readonly List<GameListItemViewModel> _allGames = [];

    public MainWindowViewModel(
        ISettingsStore settingsStore,
        IGameLibraryStore gameLibraryStore,
        IGameDiscoveryService discoveryService,
        IBackupEngine backupEngine,
        IPathResolver pathResolver,
        IProcessLockChecker processLockChecker,
        IDialogService dialogService,
        IFolderLauncher folderLauncher)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _gameLibraryStore = gameLibraryStore ?? throw new ArgumentNullException(nameof(gameLibraryStore));
        _discoveryService = discoveryService ?? throw new ArgumentNullException(nameof(discoveryService));
        _backupEngine = backupEngine ?? throw new ArgumentNullException(nameof(backupEngine));
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
        ArgumentNullException.ThrowIfNull(processLockChecker);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(folderLauncher);

        Detail = new GameDetailViewModel(
            backupEngine,
            pathResolver,
            processLockChecker,
            dialogService,
            folderLauncher,
            getSettings: () => CurrentSettings,
            saveGameAsync: SaveGameEntryAsync,
            onSnapshotsChanged: OnSnapshotsChanged,
            onBackRequested: BackToAllGames,
            onAddGameRequested: AddGame,
            onEditGameRequested: game => EditGameRequested?.Invoke(this, game));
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

    public event EventHandler? AddGameRequested;
    public event EventHandler<GameEntry>? EditGameRequested;
    public event EventHandler? SettingsRequested;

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
    private void AddGame()
    {
        AddGameRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenSettings()
    {
        SettingsRequested?.Invoke(this, EventArgs.Empty);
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
}
