using Avalonia.Controls;
using SaveBackupManager.UI.Services;
using SaveBackupManager.UI.ViewModels;

namespace SaveBackupManager.UI.Views.Dialogs;

public partial class GameEditorDialog : Window
{
    private GameEditorDialogViewModel? _subscribedVm;

    public GameEditorDialog()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_subscribedVm is not null)
        {
            _subscribedVm.CloseRequested -= OnCloseRequested;
            _subscribedVm = null;
        }

        if (DataContext is GameEditorDialogViewModel vm)
        {
            _subscribedVm = vm;
            vm.CloseRequested += OnCloseRequested;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.CloseRequested -= OnCloseRequested;
            _subscribedVm = null;
        }

        base.OnClosed(e);
    }

    private void OnCloseRequested(GameEditorResult result) => Close(result);
}
