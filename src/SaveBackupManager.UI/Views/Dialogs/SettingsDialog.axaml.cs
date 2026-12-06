using Avalonia.Controls;
using SaveBackupManager.Core.Models;
using SaveBackupManager.UI.ViewModels;

namespace SaveBackupManager.UI.Views.Dialogs;

public partial class SettingsDialog : Window
{
    private SettingsViewModel? _subscribedVm;

    public SettingsDialog()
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

        if (DataContext is SettingsViewModel vm)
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

    private void OnCloseRequested(AppSettings? settings) => Close(settings);
}
