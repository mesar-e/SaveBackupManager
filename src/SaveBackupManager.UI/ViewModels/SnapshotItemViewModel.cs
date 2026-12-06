using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using SaveBackupManager.Core.Models;

namespace SaveBackupManager.UI.ViewModels;

public sealed partial class SnapshotItemViewModel : ObservableObject
{
    public SnapshotItemViewModel(SnapshotInfo info)
    {
        Info = info ?? throw new ArgumentNullException(nameof(info));
        _note = info.Metadata.Note;
    }

    public SnapshotInfo Info { get; private set; }

    public string SnapshotId => Info.Metadata.SnapshotId;

    public string TimestampText => Info.Metadata.CreatedAtUtc
        .ToLocalTime()
        .ToString("MMM d, yyyy · HH:mm:ss", CultureInfo.InvariantCulture);

    public string SizeText => FormatBytes(Info.CompressedBytes);

    public string RawSizeText =>
        $"{Info.CompressedBytes:N0} bytes ({Info.Metadata.UncompressedBytes:N0} bytes uncompressed)";

    public string FileCountText => Info.Metadata.FileCount == 1
        ? "1 file"
        : $"{Info.Metadata.FileCount} files";

    public bool IsPreRestore => Info.Metadata.IsPreRestore;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    private string? _note;

    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    [ObservableProperty]
    private bool _isEditingNote;

    [ObservableProperty]
    private string _editingNoteText = string.Empty;

    public void BeginEditNote()
    {
        EditingNoteText = Note ?? string.Empty;
        IsEditingNote = true;
    }

    public void CancelEditNote()
    {
        IsEditingNote = false;
        EditingNoteText = string.Empty;
    }

    public void ApplyUpdatedInfo(SnapshotInfo updated)
    {
        Info = updated ?? throw new ArgumentNullException(nameof(updated));
        Note = updated.Metadata.Note;
        IsEditingNote = false;
        EditingNoteText = string.Empty;
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(SnapshotId));
        OnPropertyChanged(nameof(TimestampText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(RawSizeText));
        OnPropertyChanged(nameof(FileCountText));
        OnPropertyChanged(nameof(IsPreRestore));
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):F1} MB",
        _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB"
    };
}
