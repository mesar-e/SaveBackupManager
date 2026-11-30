# SaveBackupManager — Engineering & Architecture Guide

## 1. Product Overview

SaveBackupManager is a fast, ultra-minimalist Windows desktop utility (cross-platform ready) for safely backing up and restoring PC game save files. It combines offline game auto-detection, first-class manual path overrides, structured per-game profiles, atomic ZIP snapshots, SHA-256 deduplication, and running-game/file-lock protection.

> **Legacy Reference:** `LegacySource/ConsoleApp1/` (`Program.cs`, `games.json`, `ConsoleApp1.csproj`) is a historical console prototype. Never modify, delete, or add it to `SaveBackupManager.sln`.

## 2. Tech Stack

- **Runtime / SDK:** .NET 10 (`net10.0`, SDK 10.0.400+), C# with `<Nullable>enable</Nullable>` and `<ImplicitUsings>enable</ImplicitUsings>`.
- **Desktop UI:** Avalonia UI 11.2.x (`Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter`), MVVM via `CommunityToolkit.Mvvm`.
- **Core Engine:** Pure .NET class library (`SaveBackupManager.Core`) with zero UI or platform-specific NuGet dependencies (`System.IO.Compression`, `System.Security.Cryptography`, `System.Text.Json`, `System.Diagnostics`).
- **Testing:** xUnit (`SaveBackupManager.Tests`) covering all Core services, hashing, path resolution, lock checks, and atomic ZIP backup/restore flows.
- **Distribution:** Single-file self-contained Windows executable (`win-x64`, `PublishSingleFile=true`, `SelfContained=true`, `IncludeNativeLibrariesForSelfExtract=true`).

## 3. Solution & Folder Structure

```text
SaveBackupManager/
├── .gitignore
├── GEMINI.md
├── ROADMAP.md
├── SaveBackupManager.sln
├── LegacySource/                     # Untouched legacy prototype (not in .sln)
│   └── ConsoleApp1/
├── src/
│   ├── SaveBackupManager.Core/
│   │   ├── Models/                   # Immutable records & DTOs (GameEntry, SnapshotInfo, AppSettings, ManifestEntry)
│   │   ├── Abstractions/             # Interfaces (IBackupEngine, IContentHasher, IProcessLockChecker, IPathResolver, etc.)
│   │   ├── Services/                 # Implementations (ZipBackupEngine, Sha256ContentHasher, GameDiscoveryService, etc.)
│   │   ├── Storage/                  # JSON stores (JsonSettingsStore, JsonGameLibraryStore, ManifestRepository)
│   │   └── Resources/
│   │       └── manifest.json         # Embedded offline Ludusavi/PCGamingWiki-style Windows save manifest
│   └── SaveBackupManager.UI/
│       ├── App.axaml / App.axaml.cs  # DI composition root + global styles
│       ├── Program.cs
│       ├── Styles/
│       │   ├── Tokens.axaml          # Color, typography, spacing, corner-radius tokens
│       │   ├── Controls.axaml        # Button, TextBox, ListBox, ComboBox styles
│       │   └── Motion.axaml          # Interruptible Avalonia Transitions (press scale, hover, dialog reveal)
│       ├── ViewModels/               # ObservableObject ViewModels (MainWindowViewModel, GameDetailViewModel, etc.)
│       └── Views/                    # AXAML Views & Dialogs (MainWindow, GameDetailView, GameEditorDialog, SettingsView)
└── tests/
    └── SaveBackupManager.Tests/
        ├── Models/
        ├── Services/
        └── Helpers/                  # TempDirectoryFixture for isolated filesystem tests
```

## 4. Architectural Rules & Guardrails

### 4.1 Layering & Separation
- `SaveBackupManager.Core` must never reference Avalonia, `CommunityToolkit.Mvvm`, or any UI assembly.
- All I/O, hashing, ZIP creation, ZIP extraction, process checks, and HTTP manifest fetches must be asynchronous (`CancellationToken` supported) and report progress via `IProgress<TransferProgress>` where applicable.
- No business logic in AXAML code-behind (`*.axaml.cs`). Code-behind is strictly limited to `InitializeComponent()` and thin OS/window interop (e.g., Avalonia `StorageProvider` folder picker).

### 4.2 Filesystem, Storage & Data Integrity
- **App Config Directory:** `%AppData%\SaveBackupManager\` (`Environment.SpecialFolder.ApplicationData`):
  - `settings.json` — user preferences (`BackupRootPath`, `CompressionLevel`, `ManifestUrl`, `LastManifestUpdatedUtc`).
  - `games.json` — persisted library of detected + custom + overridden games.
  - `manifest.json` — optional user-updated manifest (falls back to embedded `Resources/manifest.json`).
- **Backup Storage Layout:** `<BackupRoot>/<SanitizedGameName>/<SanitizedProfileName>/<Timestamp>.zip`
  - Default `<BackupRoot>`: `<MyDocuments>\GameBackups`.
  - Timestamp format: `yyyy-MM-dd_HH-mm-ss` (local time). Pre-restore safety snapshots use `<Timestamp>_pre-restore.zip`.
  - Path sanitization strips/replaces invalid filename chars (`Path.GetInvalidFileNameChars()`), trims trailing dots/spaces, and rejects reserved Windows device names (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`9`, `LPT1`–`9`).
- **Atomic Writes (Mandatory):**
  - Every backup writes to `<Timestamp>.zip.tmp` first, flushes/disposes the `ZipArchive`, then atomically promotes via `File.Move(tmpPath, finalPath, overwrite: false)`.
  - On cancellation or exception, `<Timestamp>.zip.tmp` must be deleted in a `finally`/`catch` cleanup block.
  - JSON config writes use the same `.tmp` → `File.Move(..., overwrite: true)` pattern.
- **ZIP Internal Structure & Portability:**
  - Every snapshot ZIP is self-contained:
    - `__sbm_meta.json` at the archive root (stores `SnapshotMetadata`: ID, GameId, ProfileName, CreatedAtUtc, ContentHash, Note, IsPreRestore, SlotMappings).
    - Save files stored under `slots/<slotIndex>/<relative-path>` (forward-slash normalized).
  - Preserve `LastWriteTime` on both backup and restore (clamped to valid ZIP DOS range `1980-01-01` through `2107-12-31`).
  - Default compression: `CompressionLevel.Fastest`.
  - **Zip-Slip Protection:** During restore, validate every extracted destination path with `Path.GetFullPath(dest).StartsWith(Path.GetFullPath(slotRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)`.
- **Safe Clean-Replace Restore Sequence:**
  1. Run `IProcessLockChecker` (block if game process is running or live save files are locked).
  2. Verify target `.zip` opens cleanly and passes Zip-Slip/metadata validation.
  3. Automatically create a pre-restore snapshot (`IsPreRestore = true`) of the current live save folders (if any exist).
  4. Clean-replace each target save directory (remove orphan files/directories not in the snapshot), then extract all entries for that slot and restore `LastWriteTime`.
- **SHA-256 Deduplication:**
  - Compute deterministic SHA-256 over all configured save paths in ordinal order of `(slotIndex, normalizedRelativePath)`, feeding slot index, UTF-8 relative path, file byte length, and raw bytes into `IncrementalHash`.
  - Compare against the latest snapshot's `ContentHash` in the active profile. If identical, return `BackupPrecheckStatus.DuplicateDetected` and prompt: `"Nothing has changed since your last backup. Do you still want to create a new backup?"`
- **Manifest Override Protection:**
  - Every `GameEntry` has `IsCustomGame` and `IsUserCustomized`.
  - Any manual edit to a game's `SavePaths` or `ProcessNames` sets `IsUserCustomized = true`.
  - Manifest rescans and online manifest updates must never overwrite `SavePaths` or `ProcessNames` on entries where `IsUserCustomized == true` or `IsCustomGame == true`.

## 5. Data Schemas (JSON)

### `settings.json`
```json
{
  "schemaVersion": 1,
  "backupRootPath": "C:\\Users\\<User>\\Documents\\GameBackups",
  "compressionLevel": "Fastest",
  "checkRunningProcesses": true,
  "manifestUrl": "https://raw.githubusercontent.com/mesar-e/SaveBackupManager/main/src/SaveBackupManager.Core/Resources/manifest.json",
  "lastManifestUpdatedUtc": null
}
```

### `games.json`
```json
{
  "schemaVersion": 1,
  "games": [
    {
      "id": "cyberpunk-2077",
      "name": "Cyberpunk 2077",
      "savePaths": [
        "%USERPROFILE%\\Saved Games\\CD Projekt Red\\Cyberpunk 2077"
      ],
      "processNames": ["Cyberpunk2077"],
      "activeProfile": "Default",
      "profiles": ["Default", "Modded"],
      "isCustomGame": false,
      "isUserCustomized": false
    }
  ]
}
```

### `manifest.json` (Bundled & Updatable Offline Manifest)
```json
{
  "schemaVersion": 1,
  "updatedAtUtc": "2026-11-30T00:00:00Z",
  "games": [
    {
      "id": "cyberpunk-2077",
      "name": "Cyberpunk 2077",
      "savePathTemplates": [
        "<winSavedGames>/CD Projekt Red/Cyberpunk 2077"
      ],
      "processNames": ["Cyberpunk2077"]
    }
  ]
}
```

Supported path placeholders in `PathResolver`: `<winUserProfile>`, `<winDocuments>`, `<winAppData>`, `<winLocalAppData>`, `<winLocalAppDataLow>`, `<winSavedGames>`, `<winPublic>`, `<steamUserdata>`, plus standard `%ENV_VAR%` expansion.

### `__sbm_meta.json` (Embedded inside each Snapshot `.zip`)
```json
{
  "schemaVersion": 1,
  "snapshotId": "2026-11-30_20-15-04",
  "gameId": "cyberpunk-2077",
  "gameName": "Cyberpunk 2077",
  "profileName": "Default",
  "createdAtUtc": "2026-11-30T17:15:04Z",
  "contentHash": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
  "fileCount": 42,
  "uncompressedBytes": 18432000,
  "note": "Before Phantom Liberty finale",
  "isPreRestore": false,
  "slots": [
    { "index": 0, "originalPath": "%USERPROFILE%\\Saved Games\\CD Projekt Red\\Cyberpunk 2077" }
  ]
}
```

## 6. Avalonia UI Design System & Motion Rules (Operate Mode)

Adapted from `impeccable` (Operate Mode) and `emil-design-eng` for native Avalonia AXAML:

### 6.1 Layout & Anti-Bloat Rules
- **Master-Detail Split:** 280px left game library rail + fluid detail pane (`MinWidth="960"`, `MinHeight="620"`, default `1120x700`).
- **40%+ Open Space:** Generous canvas padding (36px horizontal, 32px vertical) and clear vertical rhythm (24px between sections, 8px–12px between list items).
- **Zero Noise:** No status-bar footer, no SHA-256 hashes displayed in the UI, no IOPS/sync telemetry, no decorative badges.
- **One Primary Action per View:** Only **Back Up Now** uses the bold accent fill. Secondary actions (Restore, Edit Paths, Open Folder, Delete, Settings) use quiet ghost/icon buttons or subtle inline actions.
- **Exhaust Inline Alternatives Before Modals:** Profile switching and optional snapshot notes happen inline. Dialogs are reserved strictly for high-stakes confirmations (Duplicate Backup prompt, Running Game / File Lock warning, Restore confirmation, Add/Edit Game).

### 6.2 High-Contrast Matte Dark Tokens (`Tokens.axaml`)
- `BgCanvas`: `#0E0F12` (main detail canvas)
- `BgSurface`: `#15171C` (left sidebar & dialog surface)
- `BgElevated`: `#1D2028` (hover/input/card surface)
- `BorderSubtle`: `#262A34` (1px hairline dividers)
- `TextPrimary`: `#F3F4F6` (crisp off-white)
- `TextSecondary`: `#9CA3AF`
- `TextMuted`: `#6B7280`
- `AccentPrimary`: `#3B82F6` / `AccentHover`: `#2563EB` / `AccentPressed`: `#1D4ED8` / `AccentSubtle`: `#1A3B82F6`
- `SemanticSuccess`: `#22C55E` | `SemanticWarning`: `#F59E0B` | `SemanticDanger`: `#EF4444`
- **Typography:** Single family (`Inter`, fallback `Segoe UI`). Fixed scale: `24px SemiBold` (Game Title), `15px SemiBold` (Section Header), `14px Regular/Medium` (Body & List Rows), `12px Regular` (Paths & Timestamps).

### 6.3 Native Avalonia Motion (`Motion.axaml`)
- **Custom Easing:** Strong ease-out `SplineEasing(0.23, 1, 0.32, 1)`. Never use ease-in for UI elements.
- **Tactile Press Feedback:** All buttons transition `RenderTransform` to `scale(0.97)` on `:pressed` (`TransformOperationsTransition`, `140ms`, ease-out).
- **Hover / State Transitions:** `BrushTransition` on `Background` and `BorderBrush` (`150ms`). Never animate layout properties (`Width`, `Height`, `Margin`, `Padding`).
- **Interruptibility:** Always use Avalonia `Transitions` (interruptible) instead of `KeyFrame` animations for interactive UI.
- **Frequency Rule:** Zero animation on keyboard-driven search filtering or list selection switching.
- **Dialogs:** Reveal from `scale(0.96)` + `Opacity: 0` → `scale(1)` + `Opacity: 1` (`180ms` ease-out); never `scale(0)`.

## 7. Verification CLI Commands

Run these from the repo root (`d:\Dev\C#\SaveBackupManager`) after every milestone:

```powershell
dotnet build SaveBackupManager.sln --configuration Debug
dotnet test SaveBackupManager.sln --verbosity normal
```

For Windows single-file release publishing (Milestone 7+):

```powershell
dotnet publish src/SaveBackupManager.UI/SaveBackupManager.UI.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
```
