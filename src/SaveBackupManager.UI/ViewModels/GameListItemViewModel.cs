using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class GameListItemViewModel : ObservableObject
{
    public GameListItemViewModel(GameEntry game)
    {
        Game = game ?? throw new ArgumentNullException(nameof(game));
    }

    public GameEntry Game { get; private set; }

    public string Id => Game.Id;
    public string Name => Game.Name;
    public string ActiveProfile => Game.ActiveProfile;
    public IReadOnlyList<string> SavePaths => Game.SavePaths;
    public string PrimarySavePath => Game.SavePaths.FirstOrDefault() ?? "No save path configured";
    public int ExtraSavePathCount => Math.Max(0, Game.SavePaths.Count - 1);
    public bool HasExtraSavePaths => ExtraSavePathCount > 0;
    public string ExtraSavePathsText => $"+{ExtraSavePathCount} more";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SnapshotCountText))]
    private int _snapshotCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastBackupText))]
    private DateTimeOffset? _lastBackupUtc;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCover))]
    private Bitmap? _coverBitmap;

    public bool HasCover => CoverBitmap is not null;

    public string SnapshotCountText => SnapshotCount switch
    {
        0 => "No backups",
        1 => "1 backup",
        _ => $"{SnapshotCount} backups"
    };

    public string LastBackupText
    {
        get
        {
            if (LastBackupUtc is null)
            {
                return "Never";
            }

            var elapsed = DateTimeOffset.UtcNow - LastBackupUtc.Value;
            if (elapsed.TotalMinutes < 1)
            {
                return "Just now";
            }

            if (elapsed.TotalHours < 1)
            {
                return $"{(int)elapsed.TotalMinutes}m ago";
            }

            if (elapsed.TotalDays < 1)
            {
                return $"{(int)elapsed.TotalHours}h ago";
            }

            if (elapsed.TotalDays < 30)
            {
                return $"{(int)elapsed.TotalDays}d ago";
            }

            return LastBackupUtc.Value.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
        }
    }

    public void UpdateSnapshotSummary(int count, DateTimeOffset? lastBackupUtc)
    {
        SnapshotCount = count;
        LastBackupUtc = lastBackupUtc;
    }

    public void UpdateCover(Bitmap? bitmap)
    {
        CoverBitmap = bitmap;
    }

    public void UpdateGame(GameEntry updatedGame)
    {
        Game = updatedGame ?? throw new ArgumentNullException(nameof(updatedGame));
        OnPropertyChanged(nameof(Game));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(ActiveProfile));
        OnPropertyChanged(nameof(SavePaths));
        OnPropertyChanged(nameof(PrimarySavePath));
        OnPropertyChanged(nameof(ExtraSavePathCount));
        OnPropertyChanged(nameof(HasExtraSavePaths));
        OnPropertyChanged(nameof(ExtraSavePathsText));
    }
}
