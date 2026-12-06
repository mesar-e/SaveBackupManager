using CommunityToolkit.Mvvm.ComponentModel;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class ProfileChipViewModel : ObservableObject
{
    public ProfileChipViewModel(string name, bool isActive)
    {
        Name = name;
        _isActive = isActive;
    }

    public string Name { get; }

    [ObservableProperty]
    private bool _isActive;
}
