using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SaveBackupManager.Core.Services;
using SaveBackupManager.Core.Storage;
using SaveBackupManager.UI.Services;
using SaveBackupManager.UI.ViewModels;
using SaveBackupManager.UI.Views;

namespace SaveBackupManager.UI;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settingsStore = new JsonSettingsStore();
            var gameLibraryStore = new JsonGameLibraryStore();
            var pathResolver = new PathResolver();
            var manifestRepository = new ManifestRepository();
            var discoveryService = new GameDiscoveryService(manifestRepository, pathResolver);
            var contentHasher = new Sha256ContentHasher();
            var lockChecker = new ProcessLockChecker();
            var backupEngine = new ZipBackupEngine(pathResolver, contentHasher, lockChecker);
            var coverArtService = new CoverArtService();
            var coverBitmapCache = new CoverBitmapCache();
            var themeService = new ThemeService();
            var folderLauncher = new OsFolderLauncher();
            var dialogService = new AvaloniaDialogService(() => desktop.MainWindow, themeService);

            var mainVm = new MainWindowViewModel(
                settingsStore,
                gameLibraryStore,
                discoveryService,
                backupEngine,
                pathResolver,
                lockChecker,
                dialogService,
                folderLauncher,
                manifestRepository,
                coverArtService,
                coverBitmapCache,
                themeService);

            var mainWindow = new MainWindow
            {
                DataContext = mainVm
            };

            EventHandler? onOpened = null;
            onOpened = (_, _) =>
            {
                mainWindow.Opened -= onOpened;
                _ = mainVm.InitializeAsync();
            };
            mainWindow.Opened += onOpened;

            desktop.Exit += (_, _) =>
            {
                settingsStore.Dispose();
                gameLibraryStore.Dispose();
                manifestRepository.Dispose();
                coverArtService.Dispose();
            };

            desktop.MainWindow = mainWindow;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
