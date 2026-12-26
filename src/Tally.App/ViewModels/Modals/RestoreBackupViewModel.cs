using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.Core.Services;

namespace Tally.App.ViewModels.Modals;

public sealed class BackupFileRowViewModel
{
    public DriveFileInfo File { get; }
    public string DateLabel { get; }
    public long SizeBytes => File.Size;
    public string SizeDisplay { get; }
    public string ModifiedDisplay { get; }

    public BackupFileRowViewModel(DriveFileInfo file)
    {
        File = file;
        DateLabel = file.Name.Replace("backup-", "", StringComparison.Ordinal).Replace(".json", "", StringComparison.Ordinal);
        SizeDisplay = file.Size >= 1024 * 1024
            ? $"{file.Size / (1024.0 * 1024.0):0.00} MB"
            : $"{file.Size / 1024.0:0.0} KB";
        ModifiedDisplay = file.ModifiedTime ?? "—";
    }
}

public sealed partial class RestoreBackupViewModel : ObservableObject
{
    public ObservableCollection<BackupFileRowViewModel> Backups { get; } = [];
    [ObservableProperty] private BackupFileRowViewModel? _selectedBackup;
    public DriveFileInfo? ConfirmedBackup { get; private set; }

    public bool HasSelection => SelectedBackup is not null;

    partial void OnSelectedBackupChanged(BackupFileRowViewModel? value) => OnPropertyChanged(nameof(HasSelection));

    public event Action? RequestClose;

    public RestoreBackupViewModel(IEnumerable<DriveFileInfo> files)
    {
        foreach (var f in files)
        {
            Backups.Add(new BackupFileRowViewModel(f));
        }
        SelectedBackup = Backups.FirstOrDefault();
    }

    [RelayCommand]
    private void Restore()
    {
        if (SelectedBackup is null) return;
        ConfirmedBackup = SelectedBackup.File;
        RequestClose?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        ConfirmedBackup = null;
        RequestClose?.Invoke();
    }
}
