using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class LockWarningDialogViewModel : ObservableObject
{
    public LockWarningDialogViewModel(string operationName, LockCheckResult lockResult)
    {
        ArgumentNullException.ThrowIfNull(lockResult);

        Title = $"Cannot {operationName}";
        Subtitle = "Close the running game or release locked save files, then try again.";
        RunningProcesses = lockResult.RunningProcesses;
        LockedFiles = lockResult.LockedFiles;
    }

    public string Title { get; }
    public string Subtitle { get; }
    public IReadOnlyList<string> RunningProcesses { get; }
    public IReadOnlyList<string> LockedFiles { get; }

    public bool HasRunningProcesses => RunningProcesses.Count > 0;
    public bool HasLockedFiles => LockedFiles.Count > 0;

    public event Action? CloseRequested;

    [RelayCommand]
    private void Dismiss() => CloseRequested?.Invoke();
}
