using SaveBackupManager.Core.Models;

namespace SaveBackupManager.UI.Services;

public enum GameEditorOutcome
{
    Cancelled,
    Saved,
    Removed
}

public sealed record GameEditorResult(GameEditorOutcome Outcome, GameEntry? Game);

public interface IDialogService
{
    Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        bool isDestructive = false);

    Task ShowLockWarningAsync(string operationName, LockCheckResult lockResult);

    Task<GameEditorResult> ShowGameEditorAsync(
        GameEntry? existingGame,
        IReadOnlyCollection<string> existingGameIds);

    Task<AppSettings?> ShowSettingsAsync(
        AppSettings currentSettings,
        Func<AppSettings, Task<ManifestUpdateResult>> updateManifestAsync);
}
