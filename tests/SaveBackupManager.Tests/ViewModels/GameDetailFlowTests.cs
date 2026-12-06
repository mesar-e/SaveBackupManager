using System.Text.Json;
using SaveBackupManager.Core.Abstractions;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Services;
using SaveBackupManager.Core.Storage;
using SaveBackupManager.Tests.Helpers;
using SaveBackupManager.UI.Services;
using SaveBackupManager.UI.ViewModels;

namespace SaveBackupManager.Tests.ViewModels;

public sealed class GameDetailFlowTests
{
    private static async Task<(
        MainWindowViewModel MainVm,
        FakeDialogService Dialogs,
        FakeFolderLauncher Folders,
        string SaveDir,
        string BackupRoot,
        string AppDataDir)> CreateHarnessAsync(
        TempDirectoryFixture fixture,
        IReadOnlyCollection<string>? runningProcesses = null,
        Func<DateTimeOffset>? clock = null)
    {
        var appDataDir = fixture.CreateSubDirectory("AppData");
        var savedGamesDir = fixture.CreateSubDirectory("SavedGames");
        var saveDir = fixture.CreateSubDirectory("SavedGames", "CD Projekt Red", "Cyberpunk 2077");
        var backupRoot = fixture.CreateSubDirectory("Backups");

        await File.WriteAllTextAsync(Path.Combine(saveDir, "save.dat"), "initial-save-v1");

        var manifest = new ManifestFile
        {
            SchemaVersion = 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            Games =
            [
                new ManifestEntry
                {
                    Id = "cyberpunk-2077",
                    Name = "Cyberpunk 2077",
                    SavePathTemplates = ["<winSavedGames>/CD Projekt Red/Cyberpunk 2077"],
                    ProcessNames = ["Cyberpunk2077"]
                }
            ]
        };

        var manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        await File.WriteAllTextAsync(Path.Combine(appDataDir, "manifest.json"), manifestJson);

        var settingsStore = new JsonSettingsStore(appDataDir);
        await settingsStore.SaveAsync(new AppSettings
        {
            BackupRootPath = backupRoot,
            CheckRunningProcesses = true
        });

        var libraryStore = new JsonGameLibraryStore(appDataDir);
        var resolver = new PathResolver(new PathResolverEnvironment { SavedGames = savedGamesDir });
        var manifestRepo = new ManifestRepository(appDataDir);
        var discovery = new GameDiscoveryService(manifestRepo, resolver);
        var hasher = new Sha256ContentHasher();
        var lockChecker = new ProcessLockChecker(() => runningProcesses ?? []);
        var engine = new ZipBackupEngine(resolver, hasher, lockChecker, clock);
        var dialogs = new FakeDialogService();
        var folders = new FakeFolderLauncher();

        var mainVm = new MainWindowViewModel(
            settingsStore,
            libraryStore,
            discovery,
            engine,
            resolver,
            lockChecker,
            dialogs,
            folders,
            manifestRepo,
            new NullCoverArtService(),
            new CoverBitmapCache(),
            new ThemeService());

        await mainVm.InitializeAsync();
        if (mainVm.SelectedGame is not null)
        {
            await mainVm.Detail.LoadGameAsync(mainVm.SelectedGame.Game);
        }

        return (mainVm, dialogs, folders, saveDir, backupRoot, appDataDir);
    }

    [Fact]
    public async Task BackupDuplicateModifyTestRestoreAndLiveRestoreFlow_WorksEndToEnd()
    {
        using var fixture = new TempDirectoryFixture();
        var now = new DateTimeOffset(2026, 12, 6, 15, 0, 0, TimeSpan.FromHours(3));
        var (mainVm, dialogs, folders, saveDir, backupRoot, _) = await CreateHarnessAsync(
            fixture,
            clock: () => now);

        Assert.NotNull(mainVm.SelectedGame);
        Assert.Equal("cyberpunk-2077", mainVm.Detail.Game?.Id);

        // 1. First backup succeeds without confirmation modal
        mainVm.Detail.BackupNote = "First checkpoint";
        await mainVm.Detail.BackupNowAsync();

        Assert.Empty(dialogs.ConfirmCalls);
        Assert.Single(mainVm.Detail.Snapshots);
        Assert.Equal("First checkpoint", mainVm.Detail.Snapshots[0].Note);
        Assert.Equal("Backup created.", mainVm.Detail.InlineNoticeText);

        // 2. Second backup with no changes triggers SHA-256 duplicate ConfirmDialog (user cancels)
        dialogs.NextConfirmResult = false;
        await mainVm.Detail.BackupNowAsync();

        Assert.Single(dialogs.ConfirmCalls);
        Assert.Equal("No Changes Detected", dialogs.ConfirmCalls[0].Title);
        Assert.Single(mainVm.Detail.Snapshots);

        // 3. Modify save file -> backup proceeds without duplicate modal
        now = now.AddMinutes(1);
        var saveFile = Path.Combine(saveDir, "save.dat");
        await File.WriteAllTextAsync(saveFile, "modified-save-v2");
        await File.WriteAllTextAsync(Path.Combine(saveDir, "orphan.tmp"), "extra");
        await mainVm.Detail.BackupNowAsync();

        Assert.Single(dialogs.ConfirmCalls);
        Assert.Equal(2, mainVm.Detail.Snapshots.Count);

        // 4. Test Restore extracts to _SandboxRestore with no modal and reveals Open Folder action
        var v1Snapshot = mainVm.Detail.Snapshots[1];
        await mainVm.Detail.TestRestoreSnapshotCommand.ExecuteAsync(v1Snapshot);

        Assert.Single(dialogs.ConfirmCalls); // still no new modal
        Assert.True(mainVm.Detail.HasNoticeActionFolder);
        Assert.Contains("_SandboxRestore", mainVm.Detail.NoticeActionFolderPath);
        Assert.Equal("modified-save-v2", await File.ReadAllTextAsync(saveFile));

        mainVm.Detail.OpenNoticeFolderCommand.Execute(null);
        Assert.Contains(mainVm.Detail.NoticeActionFolderPath!, folders.OpenedPaths);

        // 5. Live Restore confirms, clean-replaces live files, and surfaces pre-restore snapshot
        now = now.AddMinutes(1);
        dialogs.NextConfirmResult = true;
        await mainVm.Detail.RestoreSnapshotCommand.ExecuteAsync(v1Snapshot);

        Assert.Equal(2, dialogs.ConfirmCalls.Count);
        Assert.Equal("Restore Snapshot", dialogs.ConfirmCalls[1].Title);
        Assert.Equal("initial-save-v1", await File.ReadAllTextAsync(saveFile));
        Assert.False(File.Exists(Path.Combine(saveDir, "orphan.tmp")));
        Assert.Equal(3, mainVm.Detail.Snapshots.Count);
        Assert.Contains(mainVm.Detail.Snapshots, s => s.IsPreRestore);
    }

    [Fact]
    public async Task InlineProfileCreationAndSwitching_PersistsAcrossRestart()
    {
        using var fixture = new TempDirectoryFixture();
        var (mainVm, _, _, _, _, appDataDir) = await CreateHarnessAsync(fixture);

        mainVm.Detail.BeginAddProfileCommand.Execute(null);
        mainVm.Detail.NewProfileName = "Modded";
        await mainVm.Detail.ConfirmAddProfileCommand.ExecuteAsync(null);

        Assert.False(mainVm.Detail.IsAddingProfile);
        Assert.Equal("Modded", mainVm.Detail.Game?.ActiveProfile);
        Assert.Equal("Modded", mainVm.SelectedGame?.ActiveProfile);
        Assert.Equal(2, mainVm.Detail.Profiles.Count);

        // Re-create stores/VM against same AppData directory to simulate restart
        var settingsStore2 = new JsonSettingsStore(appDataDir);
        var libraryStore2 = new JsonGameLibraryStore(appDataDir);
        var loadedGames = await libraryStore2.LoadAsync();
        var savedGame = Assert.Single(loadedGames);

        Assert.Equal("Modded", savedGame.ActiveProfile);
        Assert.Contains("Modded", savedGame.Profiles);
    }

    [Fact]
    public async Task RunningProcess_BlocksBackupWithLockWarningDialog()
    {
        using var fixture = new TempDirectoryFixture();
        var (mainVm, dialogs, _, _, _, _) = await CreateHarnessAsync(
            fixture,
            runningProcesses: ["Cyberpunk2077"]);

        await mainVm.Detail.BackupNowAsync();

        Assert.Single(dialogs.LockWarnings);
        Assert.Equal("Back Up", dialogs.LockWarnings[0].Operation);
        Assert.Contains("Cyberpunk2077", dialogs.LockWarnings[0].Result.RunningProcesses, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(mainVm.Detail.Snapshots);
    }

    private sealed class FakeDialogService : IDialogService
    {
        public bool NextConfirmResult { get; set; } = true;
        public List<(string Title, string Message, bool IsDestructive)> ConfirmCalls { get; } = [];
        public List<(string Operation, LockCheckResult Result)> LockWarnings { get; } = [];

        public Task<bool> ShowConfirmAsync(
            string title,
            string message,
            string confirmLabel = "Confirm",
            string cancelLabel = "Cancel",
            bool isDestructive = false)
        {
            ConfirmCalls.Add((title, message, isDestructive));
            return Task.FromResult(NextConfirmResult);
        }

        public Task ShowLockWarningAsync(string operationName, LockCheckResult lockResult)
        {
            LockWarnings.Add((operationName, lockResult));
            return Task.CompletedTask;
        }

        public Task<GameEditorResult> ShowGameEditorAsync(
            GameEntry? existingGame,
            IReadOnlyCollection<string> existingGameIds) =>
            Task.FromResult(new GameEditorResult(GameEditorOutcome.Cancelled, null));

        public Task<AppSettings?> ShowSettingsAsync(
            AppSettings currentSettings,
            Func<AppSettings, Task<ManifestUpdateResult>> updateManifestAsync) =>
            Task.FromResult<AppSettings?>(null);
    }

    private sealed class FakeFolderLauncher : IFolderLauncher
    {
        public List<string> OpenedPaths { get; } = [];

        public bool OpenFolder(string path)
        {
            OpenedPaths.Add(path);
            return true;
        }
    }

    private sealed class NullCoverArtService : ICoverArtService
    {
        public Task<string?> ResolveCoverImagePathAsync(GameEntry game, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }
}
