using CommunityToolkit.Mvvm.ComponentModel;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class EditablePathRowViewModel : ObservableObject
{
    public EditablePathRowViewModel(string path = "") => _path = path;

    [ObservableProperty]
    private string _path;
}
