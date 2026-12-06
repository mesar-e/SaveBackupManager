using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Services;
using SaveBackupManager.Core.Storage;
using SaveBackupManager.Tests.Helpers;
using SaveBackupManager.UI.Services;
using SaveBackupManager.UI.ViewModels;

namespace SaveBackupManager.Tests.ViewModels;

public sealed class Milestone7DialogTests
{
    [Fact]
    public void GameEditorDialogViewModel_AddMode_ValidatesGeneratesUniqueSlugAndNormalizesProcesses()
    {
        var dialogService = new StubDialogService();
        var vm = new GameEditorDialogViewModel(
            existingGame: null,
            existingGameIds: ["hollow-knight"],
            dialogService,
            (_, _) => Task.FromResult<string?>(null));

        GameEditorResult? closedResult = null;
        vm.CloseRequested += r => closedResult = r;

        vm.SaveCommand.Execute(null);
        Assert.True(vm.HasValidationError);
        Assert.Null(closedResult);

        vm.Name = "Hollow Knight";
        vm.SaveCommand.Execute(null);
        Assert.True(vm.HasValidationError);
        Assert.Null(closedResult);

        vm.SavePathRows[0].Path = @"C:\Saves\HK";
        vm.AddPathRowCommand.Execute(null);
        vm.SavePathRows[1].Path = @"c:\saves\hk"; // duplicate case-insensitive
        vm.AddPathRowCommand.Execute(null);
        vm.SavePathRows[2].Path = @"C:\Saves\HK_Alt";
        vm.ProcessNamesText = "hollow_knight.exe; Hollow_Knight ; custom_proc.EXE";

        vm.SaveCommand.Execute(null);

        Assert.False(vm.HasValidationError);
        Assert.NotNull(closedResult);
        Assert.Equal(GameEditorOutcome.Saved, closedResult.Outcome);
        Assert.NotNull(closedResult.Game);
        Assert.Equal("hollow-knight-2", closedResult.Game.Id);
        Assert.True(closedResult.Game.IsCustomGame);
        Assert.True(closedResult.Game.IsUserCustomized);
        Assert.Equal([@"C:\Saves\HK", @"C:\Saves\HK_Alt"], closedResult.Game.SavePaths);
        Assert.Equal(["hollow_knight", "custom_proc"], closedResult.Game.ProcessNames);
    }

    [Fact]
    public async Task GameEditorDialogViewModel_EditMode_FlagsUserCustomizedAndConfirmsRemoval()
    {
        var existing = new GameEntry
        {
            Id = "cyberpunk-2077",
            Name = "Cyberpunk 2077",
            SavePaths = [@"C:\Saves\CP2077"],
            ProcessNames = ["Cyberpunk2077"],
            ActiveProfile = "Modded",
            Profiles = ["Default", "Modded"],
            IsCustomGame = false,
            IsUserCustomized = false
        };

        var dialogService = new StubDialogService { NextConfirmResult = true };
        var vm = new GameEditorDialogViewModel(
            existing,
            ["cyberpunk-2077"],
            dialogService,
            (_, _) => Task.FromResult<string?>(@"D:\CustomSaves\CP2077"));

        await vm.BrowsePathCommand.ExecuteAsync(vm.SavePathRows[0]);
        Assert.Equal(@"D:\CustomSaves\CP2077", vm.SavePathRows[0].Path);

        GameEditorResult? savedResult = null;
        vm.CloseRequested += r => savedResult = r;
        vm.SaveCommand.Execute(null);

        Assert.NotNull(savedResult);
        Assert.Equal(GameEditorOutcome.Saved, savedResult.Outcome);
        Assert.True(savedResult.Game!.IsUserCustomized);
        Assert.False(savedResult.Game.IsCustomGame);
        Assert.Equal("Modded", savedResult.Game.ActiveProfile);

        GameEditorResult? removedResult = null;
        var vm2 = new GameEditorDialogViewModel(
            existing,
            ["cyberpunk-2077"],
            dialogService,
            (_, _) => Task.FromResult<string?>(null));
        vm2.CloseRequested += r => removedResult = r;

        await vm2.RemoveGameCommand.ExecuteAsync(null);
        Assert.NotNull(removedResult);
        Assert.Equal(GameEditorOutcome.Removed, removedResult.Outcome);
    }

    [Fact]
    public async Task SettingsViewModel_HandlesManifestSuccessFailureAndSave()
    {
        var initial = new AppSettings
        {
            BackupRootPath = @"C:\Backups",
            CompressionLevel = CompressionLevel.Fastest,
            CheckRunningProcesses = true,
            LayoutMode = UiLayoutMode.MasterDetail
        };

        var failVm = new SettingsViewModel(
            initial,
            (_, _) => Task.FromResult<string?>(null),
            _ => Task.FromResult(new ManifestUpdateResult(false, 0, null, "Offline")));

        await failVm.UpdateManifestCommand.ExecuteAsync(null);
        Assert.True(failVm.IsManifestStatusError);
        Assert.Contains("Offline", failVm.ManifestStatusMessage);

        var updatedUtc = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var okVm = new SettingsViewModel(
            initial,
            (_, _) => Task.FromResult<string?>(@"D:\GameBackups"),
            _ => Task.FromResult(new ManifestUpdateResult(true, 35, updatedUtc, null)));

        await okVm.BrowseBackupRootCommand.ExecuteAsync(null);
        await okVm.UpdateManifestCommand.ExecuteAsync(null);

        Assert.False(okVm.IsManifestStatusError);
        Assert.Contains("35 games", okVm.ManifestStatusMessage);
        Assert.Equal(updatedUtc, okVm.LastManifestUpdatedUtc);

        okVm.CompressionLevel = CompressionLevel.Optimal;
        okVm.LayoutMode = UiLayoutMode.CardGrid;
        okVm.CheckRunningProcesses = false;

        AppSettings? saved = null;
        okVm.CloseRequested += s => saved = s;
        okVm.SaveCommand.Execute(null);

        Assert.NotNull(saved);
        Assert.Equal(@"D:\GameBackups", saved.BackupRootPath);
        Assert.Equal(CompressionLevel.Optimal, saved.CompressionLevel);
        Assert.Equal(UiLayoutMode.CardGrid, saved.LayoutMode);
        Assert.False(saved.CheckRunningProcesses);
        Assert.Equal(updatedUtc, saved.LastManifestUpdatedUtc);
    }

    [Fact]
    public void SettingsViewModel_LiveThemePreviewAndCancelRevert_WorksCleanly()
    {
        var initial = new AppSettings
        {
            ThemePreset = ThemePreset.EmberDark,
            BackgroundHex = "#17181E",
            ForegroundHex = "#F3F4F6",
            AccentHex = "#FF6B35"
        };

        var spyTheme = new SpyThemeService();
        var vm = new SettingsViewModel(
            initial,
            (_, _) => Task.FromResult<string?>(null),
            _ => Task.FromResult(new ManifestUpdateResult(false, 0, null, null)),
            spyTheme);

        vm.ThemePreset = ThemePreset.EmeraldNight;
        Assert.Equal("#101715", vm.BackgroundHex);
        Assert.Equal("#10B981", vm.AccentHex);
        Assert.Equal(("#101715", "#F0FDF4", "#10B981"), spyTheme.LastAppliedColors);

        vm.AccentHex = "#22D3EE";
        Assert.Equal(ThemePreset.Custom, vm.ThemePreset);
        Assert.Equal(("#101715", "#F0FDF4", "#22D3EE"), spyTheme.LastAppliedColors);

        AppSettings? cancelledResult = new AppSettings();
        vm.CloseRequested += s => cancelledResult = s;
        vm.CancelCommand.Execute(null);

        Assert.Null(cancelledResult);
        Assert.Equal(ThemePreset.EmberDark, spyTheme.LastRevertedSettings?.ThemePreset);
    }

    private sealed class SpyThemeService : IThemeService
    {
        private readonly ThemeService _inner = new();
        public (string BackgroundHex, string ForegroundHex, string AccentHex)? LastAppliedColors { get; private set; }
        public AppSettings? LastRevertedSettings { get; private set; }

        public (string BackgroundHex, string ForegroundHex, string AccentHex) GetPresetColors(ThemePreset preset) =>
            _inner.GetPresetColors(preset);

        public void ApplyTheme(AppSettings settings) => LastRevertedSettings = settings;

        public void ApplyColors(string backgroundHex, string foregroundHex, string accentHex) =>
            LastAppliedColors = (backgroundHex, foregroundHex, accentHex);
    }

    [Fact]
    public async Task MainWindowViewModel_AddEditRemoveAndSettingsUpdate_PersistWithoutDeletingZipBackups()
    {
        using var fixture = new TempDirectoryFixture();
        var appDataDir = fixture.CreateSubDirectory("AppData");
        var customSaveDir = fixture.CreateSubDirectory("CustomSaves", "HollowKnight");
        var backupRoot1 = fixture.CreateSubDirectory("Backups1");
        var backupRoot2 = fixture.CreateSubDirectory("Backups2");
        await File.WriteAllTextAsync(Path.Combine(customSaveDir, "user1.dat"), "hk-save");

        var remoteManifest = new ManifestFile
        {
            SchemaVersion = 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            Games =
            [
                new ManifestEntry
                {
                    Id = "cyberpunk-2077",
                    Name = "Cyberpunk 2077",
                    SavePathTemplates = ["<winSavedGames>/Missing"],
                    ProcessNames = ["Cyberpunk2077"]
                }
            ]
        };
        var manifestJson = JsonSerializer.Serialize(remoteManifest, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        using var httpClient = new HttpClient(new StubHttpHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(manifestJson, Encoding.UTF8, "application/json")
            }));

        using var settingsStore = new JsonSettingsStore(appDataDir);
        await settingsStore.SaveAsync(new AppSettings
        {
            BackupRootPath = backupRoot1,
            ManifestUrl = "https://example.com/manifest.json"
        });

        using var libraryStore = new JsonGameLibraryStore(appDataDir);
        var resolver = new PathResolver(new PathResolverEnvironment
        {
            SavedGames = fixture.CreateSubDirectory("SavedGames")
        });
        using var manifestRepo = new ManifestRepository(appDataDir, httpClient);
        var discovery = new GameDiscoveryService(manifestRepo, resolver);
        var engine = new ZipBackupEngine(resolver, new Sha256ContentHasher(), new ProcessLockChecker(() => []));
        var dialogs = new StubDialogService();

        var mainVm = new MainWindowViewModel(
            settingsStore,
            libraryStore,
            discovery,
            engine,
            resolver,
            new ProcessLockChecker(() => []),
            dialogs,
            new StubFolderLauncher(),
            manifestRepo,
            new NullCoverArtService(),
            new CoverBitmapCache(),
            new ThemeService());

        await mainVm.InitializeAsync();
        Assert.Empty(mainVm.FilteredGames);

        // 1. Add custom game
        var addedGame = new GameEntry
        {
            Id = "hollow-knight",
            Name = "Hollow Knight",
            SavePaths = [customSaveDir],
            ProcessNames = ["hollow_knight"],
            IsCustomGame = true,
            IsUserCustomized = true
        };
        dialogs.NextGameEditorResult = new GameEditorResult(GameEditorOutcome.Saved, addedGame);
        await mainVm.AddGameCommand.ExecuteAsync(null);

        Assert.Single(mainVm.FilteredGames);
        Assert.Equal("hollow-knight", mainVm.SelectedGame?.Id);

        // Create backup on disk before removing game
        await mainVm.Detail.BackupNowAsync();
        var backupZip = Assert.Single(mainVm.Detail.Snapshots).Info.ArchivePath;
        Assert.True(File.Exists(backupZip));

        // 2. Settings update + remote manifest update
        var nowUtc = DateTimeOffset.UtcNow;
        dialogs.NextSettingsHandler = async (current, updateManifest) =>
        {
            var res = await updateManifest(current);
            Assert.True(res.Succeeded);
            return current with
            {
                BackupRootPath = backupRoot2,
                CompressionLevel = CompressionLevel.Optimal,
                LayoutMode = UiLayoutMode.CardGrid,
                LastManifestUpdatedUtc = res.UpdatedAtUtc ?? nowUtc
            };
        };
        await mainVm.OpenSettingsCommand.ExecuteAsync(null);

        Assert.Equal(backupRoot2, mainVm.CurrentSettings.BackupRootPath);
        Assert.Equal(CompressionLevel.Optimal, mainVm.CurrentSettings.CompressionLevel);
        Assert.Equal(UiLayoutMode.CardGrid, mainVm.LayoutMode);
        Assert.NotNull(mainVm.CurrentSettings.LastManifestUpdatedUtc);

        // 3. Remove game -> removed from library, ZIP backup untouched on disk
        dialogs.NextGameEditorResult = new GameEditorResult(GameEditorOutcome.Removed, addedGame);
        await mainVm.EditGameAsync(addedGame);

        Assert.Empty(mainVm.FilteredGames);
        Assert.Null(mainVm.SelectedGame);
        Assert.Empty(await libraryStore.LoadAsync());
        Assert.True(File.Exists(backupZip));
    }

    private sealed class StubDialogService : IDialogService
    {
        public bool NextConfirmResult { get; set; } = true;
        public GameEditorResult NextGameEditorResult { get; set; } = new(GameEditorOutcome.Cancelled, null);
        public Func<AppSettings, Func<AppSettings, Task<ManifestUpdateResult>>, Task<AppSettings?>>? NextSettingsHandler { get; set; }

        public Task<bool> ShowConfirmAsync(
            string title,
            string message,
            string confirmLabel = "Confirm",
            string cancelLabel = "Cancel",
            bool isDestructive = false) =>
            Task.FromResult(NextConfirmResult);

        public Task ShowLockWarningAsync(string operationName, LockCheckResult lockResult) =>
            Task.CompletedTask;

        public Task<GameEditorResult> ShowGameEditorAsync(
            GameEntry? existingGame,
            IReadOnlyCollection<string> existingGameIds) =>
            Task.FromResult(NextGameEditorResult);

        public Task<AppSettings?> ShowSettingsAsync(
            AppSettings currentSettings,
            Func<AppSettings, Task<ManifestUpdateResult>> updateManifestAsync) =>
            NextSettingsHandler is not null
                ? NextSettingsHandler(currentSettings, updateManifestAsync)
                : Task.FromResult<AppSettings?>(null);
    }

    private sealed class StubFolderLauncher : IFolderLauncher
    {
        public bool OpenFolder(string path) => true;
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed class NullCoverArtService : ICoverArtService
    {
        public Task<string?> ResolveCoverImagePathAsync(GameEntry game, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }
}
