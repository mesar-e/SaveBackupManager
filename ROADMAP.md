# SaveBackupManager — Development Roadmap

Each milestone is scoped to 2–5 cohesive files with clear verification criteria. Mark items `[x]` only after `dotnet build` and `dotnet test` pass.

## Milestone 1: Repository Setup, Solution Scaffold & Core Domain Models
**Goal:** Initialize Git connected to `https://github.com/mesar-e/SaveBackupManager.git`, create the .NET 10 3-project solution (Core, UI, Tests), define core domain models/interfaces, and verify build + test pipeline.

- [x] Initialize Git (`main`), add `.gitignore`, connect remote `origin` (`https://github.com/mesar-e/SaveBackupManager.git`), and commit `GEMINI.md` + `ROADMAP.md`.
- [x] Scaffold `SaveBackupManager.sln`, `SaveBackupManager.Core`, `SaveBackupManager.UI` (Avalonia 11.x), and `SaveBackupManager.Tests` (xUnit).
- [x] Implement core models (`GameEntry`, `SnapshotMetadata`, `SnapshotInfo`, `AppSettings`, `ManifestEntry`, `TransferProgress`, `LockCheckResult`, `BackupPrecheckResult`) and `PathSanitizer`.
- [x] Define core service abstractions (`IBackupEngine`, `IContentHasher`, `IProcessLockChecker`, `IPathResolver`, `IGameDiscoveryService`, `ISettingsStore`, `IGameLibraryStore`).
- [x] Add `PathSanitizerTests` and `DomainModelTests`; verify `dotnet build` & `dotnet test` pass.

## Milestone 2: Persistence Stores & Offline Manifest Discovery Engine
**Goal:** Persist settings/games atomically in `%AppData%\SaveBackupManager\` and auto-detect installed game saves from the bundled offline manifest without overwriting user-customized paths.

- [x] Create embedded `Resources/manifest.json` (curated Windows save paths including legacy titles + ~30 popular PC games across Steam/GOG/Epic/Game Pass).
- [x] Implement `PathResolver` (Windows known folders, `%ENV_VAR%`, Steam userdata wildcard resolution) and `JsonSettingsStore` / `JsonGameLibraryStore` (atomic `.tmp` writes).
- [x] Implement `ManifestRepository` (embedded fallback + cached override + optional HTTP update) and `GameDiscoveryService` (disk presence filter + `IsUserCustomized` override protection).
- [x] Add unit tests for path expansion, presence filtering, and override protection.

## Milestone 3: SHA-256 Deduplication & Process/File Lock Protection
**Goal:** Detect unchanged save folders deterministically and block unsafe backup/restore writes when a game is running or files are locked.

- [x] Implement `Sha256ContentHasher` (deterministic ordinal file enumeration across multi-path slots via `IncrementalHash`).
- [x] Implement `ProcessLockChecker` (configured `.exe` process detection + OS file-lock probing).
- [x] Add unit tests verifying deterministic hashing (content change, rename, multi-slot order) and locked-file detection using open `FileStream(..., FileShare.None)`.

## Milestone 4: Atomic ZIP Backup & Safe Clean-Replace Restore Engine
**Goal:** Deliver the complete backup/restore engine with `.tmp` atomic swaps, `__sbm_meta.json`, timestamp preservation, automatic pre-restore snapshots, orphan removal, and Zip-Slip protection.

- [x] Implement `ZipBackupEngine` (`PrecheckBackupAsync`, `CreateBackupAsync`, `ListSnapshotsAsync`, `RestoreSnapshotAsync`, `DeleteSnapshotAsync`, `UpdateSnapshotNoteAsync`).
- [x] Ensure `CompressionLevel.Fastest` default, DOS timestamp clamping, `.tmp` cleanup on cancellation/failure, and Zip-Slip path validation.
- [x] Add comprehensive filesystem integration tests covering atomic backup, duplicate detection, clean-replace orphan removal, automatic pre-restore creation, and multi-path restore.

## Milestone 5: Avalonia Design System, Dual-Layout Shell & Startup Discovery
**Goal:** Build the ultra-minimalist matte-dark Avalonia UI shell, design tokens, tactile transitions, persisted dual-layout (`MasterDetail` + `CardGrid`) switching, and startup game discovery.

- [x] Add `UiLayoutMode` (`MasterDetail` / `CardGrid`) to `AppSettings` and create `Styles/Tokens.axaml`, `Styles/Controls.axaml`, and `Styles/Motion.axaml` (matte dark palette, single bold accent, Inter typography, `scale(0.97)` press transitions).
- [x] Wire dependency injection and startup initialization in `App.axaml.cs`.
- [x] Build `MainWindow.axaml`, `GameDetailView.axaml`, `GameListItemViewModel`, and `MainWindowViewModel` (switchable Master-Detail rail & Card Grid overview/drill-in, instant search filter, helpful empty states, subtle `+`, Rescan, Layout Toggle, and Settings icons).

## Milestone 6: Backup, Profile, Restore & Safety Prompt Flows
**Goal:** Connect the right-hand detail pane to live backup, profile switching, snapshot management, and safety confirmation dialogs.

- [x] Build `GameDetailView.axaml` + `GameDetailViewModel` (save path display + Explorer shortcut, profile switcher + inline `+ New Profile`, primary `Back Up Now` CTA with inline note & progress, clean snapshot list, and sandbox Test Restore).
- [x] Build lightweight confirmation dialogs (`ConfirmDialog.axaml` / `LockWarningDialog.axaml`) for SHA-256 duplicate prompt, running-game/file-lock block, and clean-replace restore confirmation.
- [x] Verify full end-to-end backup → duplicate prompt → modify save → backup → test restore → restore (+ pre-restore verification) flow and live Avalonia startup.

## Milestone 7: Manual Game/Path Editor, Settings & Single-File Publish
**Goal:** Give users full manual control over games/paths/processes, configurable `BackupRoot` + on-demand manifest updates, and a verified single-file Windows release build.

- [x] Build `GameEditorDialog.axaml` + `GameEditorDialogViewModel` (add custom game, edit/add/remove multiple save paths with native folder picker, optional `.exe` process name, automatically flagging `IsUserCustomized = true`).
- [x] Build `SettingsDialog.axaml` + `SettingsViewModel` (`BackupRoot` folder picker, compression level, process-check toggle, on-demand "Update Manifest" button with graceful offline handling).
- [x] Verify Windows `win-x64` single-file publish (`dotnet publish`) and confirm the standalone `.exe` launches cleanly with embedded `manifest.json`.

## Milestone 8: Visual & Motion Polish, Live Theme Customizer & Cover Art
**Goal:** Elevate visual polish with the warm Ember Dark default palette, Steam/custom cover art hero banners and cards, and a live theme preset & custom hex customizer.

- [x] Add `ThemePreset` + hex color fields to `AppSettings`, add `SteamAppId` / `CustomCoverPath` to `ManifestEntry` & `GameEntry`, update `manifest.json`, and implement `CoverArtService` (custom cover → local cache → Steam `librarycache` → Steam CDN / store search).
- [x] Implement `ThemeService` (presets + live color derivation) and `CoverBitmapCache` (off-thread bitmap decoding).
- [x] Upgrade `Tokens.axaml`, `Controls.axaml`, `MainWindow.axaml`, and `GameDetailView.axaml` to Ember Dark defaults, rounded vertical rail accent pill, frosted pills, and cover-art hero banner + cards.
- [x] Add live theme customizer controls to `SettingsDialog` (with Cancel revert) and optional custom cover picker to `GameEditorDialog`.
- [x] Add `CoverArtServiceTests` and theme/settings unit tests; verify `dotnet build`, `dotnet test`, `dotnet publish`, and live single-file `.exe` smoke test.

## Milestone 9: Full 15,000+ Game Ludusavi Manifest & Wildcard Path Discovery
**Goal:** Replace the 32-game starter manifest with the full Windows-filtered Ludusavi catalog (~14,700+ games) via a compact gzipped embedded resource, streaming YAML updates, and fast wildcard path expansion.

- [x] Add `YamlDotNet`, implement streaming `LudusaviManifestConverter`, and update `AppSettings.DefaultManifestUrl` to Ludusavi's official `manifest.yaml`.
- [x] Replace `Resources/manifest.json` with compact gzipped `Resources/manifest.json.gz` and update `ManifestRepository` to support `GZipStream` embedded fallback + streaming `.yaml`/`.json` remote updates.
- [x] Upgrade `PathResolver` with `<storeUserId>`/`<userId>`/`*` wildcard directory expansion, `<winProgramData>`/`<home>`/`<osUserName>` tokens, pre-cached Steam userdata accounts, and offloaded `GameDiscoveryService` execution.
- [x] Add `LudusaviManifestConverterTests`, wildcard `PathResolverTests`, and `ManifestRepository` YAML/GZip tests; verify `dotnet build`, `dotnet test`, and `dotnet publish`.
