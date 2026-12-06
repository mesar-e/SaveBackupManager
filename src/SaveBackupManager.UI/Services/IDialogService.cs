using SaveBackupManager.Core.Models;

namespace SaveBackupManager.UI.Services;

public interface IDialogService
{
    Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        bool isDestructive = false);

    Task ShowLockWarningAsync(string operationName, LockCheckResult lockResult);
}
