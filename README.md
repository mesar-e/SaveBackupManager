# SaveBackupManager

A fast, minimalist Windows desktop utility for safely backing up, organizing, and restoring PC game save files—built with **.NET 10** and **Avalonia UI**.

## Features

- **Offline Game Auto-Detection:** Ships with a compressed, Windows-filtered Ludusavi/PCGamingWiki manifest (15,000+ games) with wildcard user-ID and Steam `userdata` path resolution, plus on-demand manifest updates in Settings.
- **First-Class Manual Control:** Add custom games, override or add multiple save paths per game (for Steam, GOG, Epic, Game Pass, or modded setups), and configure `.exe` process names. User-customized paths are protected from manifest rescans.
- **Profile-Based ZIP Snapshots:** Organizes backups cleanly as `<BackupRoot>/<Game>/<Profile>/<Timestamp>.zip` (starting with `Default`, plus custom profiles like `Modded` or `Ironman`). Uses atomic `.tmp` writes, preserves file timestamps, and supports optional snapshot notes.
- **Safety & Deduplication:**
  - **Process & File-Lock Protection:** Blocks unsafe backups/restores when the game is running or files are locked.
  - **SHA-256 Deduplication:** Checks live save content hashes before backing up and prompts you if nothing has changed since your last snapshot.
  - **Safe Clean-Replace Restore:** Automatically creates a `pre-restore` snapshot of your live saves before clearing orphan files and extracting the chosen archive.
  - **Sandbox Test Restore:** Extracts a snapshot to `<BackupRoot>/_SandboxRestore/<Game>/` with the exact playable folder layout so you can verify backups without touching live saves.
- **Customizable Minimalist UI:** Switch live between **Master-Detail** and **Card Grid** layouts, customize **Background / Foreground / Accent** colors or presets in Settings, and view cached game cover art with a clean dark-gradient offline fallback.

## Tech Stack & Structure

- **Runtime:** .NET 10 (`net10.0`)
- **UI:** Avalonia UI 11.2.x + `CommunityToolkit.Mvvm`
- **Testing:** xUnit

```text
SaveBackupManager/
├── src/
│   ├── SaveBackupManager.Core/   # Pure .NET backup engine, hashing, lock checks, manifest & path resolution
│   └── SaveBackupManager.UI/     # Avalonia desktop UI, themes, ViewModels & views
├── tests/
│   └── SaveBackupManager.Tests/  # Unit & filesystem integration tests
└── LegacySource/ConsoleApp1/     # Original console prototype kept for reference
```

## Download

Grab the latest standalone single-file Windows executable from the [Releases](https://github.com/mesar-e/SaveBackupManager/releases) page—no separate .NET runtime installation required.

## Build & Run from Source

Requires the **.NET 10 SDK**.

```powershell
# Build solution
dotnet build SaveBackupManager.sln --configuration Debug

# Run tests
dotnet test SaveBackupManager.sln --verbosity normal

# Run the desktop app
dotnet run --project src/SaveBackupManager.UI/SaveBackupManager.UI.csproj

# Publish standalone single-file Windows x64 executable
dotnet publish src/SaveBackupManager.UI/SaveBackupManager.UI.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
```
