using Avalonia.Controls;
using SaveBackupManager.Core.Models;
using SaveBackupManager.UI.ViewModels;
using SaveBackupManager.UI.Views.Dialogs;

namespace SaveBackupManager.UI.Services;

public sealed class AvaloniaDialogService : IDialogService
{
    private readonly Func<Window?> _ownerProvider;

    public AvaloniaDialogService(Func<Window?> ownerProvider)
    {
        _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));
    }

    public async Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Confirm",
        string cancelLabel = "Cancel",
        bool isDestructive = false)
    {
        var owner = _ownerProvider();
        if (owner is null)
        {
            return false;
        }

        var vm = new ConfirmDialogViewModel(title, message, confirmLabel, cancelLabel, isDestructive);
        var dialog = new ConfirmDialog
        {
            DataContext = vm
        };

        return await dialog.ShowDialog<bool>(owner);
    }

    public async Task ShowLockWarningAsync(string operationName, LockCheckResult lockResult)
    {
        ArgumentNullException.ThrowIfNull(lockResult);

        var owner = _ownerProvider();
        if (owner is null)
        {
            return;
        }

        var vm = new LockWarningDialogViewModel(operationName, lockResult);
        var dialog = new LockWarningDialog
        {
            DataContext = vm
        };

        await dialog.ShowDialog(owner);
    }
}
