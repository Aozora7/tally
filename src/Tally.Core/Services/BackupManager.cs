using Tally.Core.Stores;

namespace Tally.Core.Services;

public sealed class BackupManager
{
    private readonly GoogleDriveClient _drive;
    private readonly SettingsStore _settings;

    public BackupManager(GoogleDriveClient drive, SettingsStore settings)
    {
        _drive = drive;
        _settings = settings;
    }

    public static bool IsBackupFileName(string name) =>
        name.StartsWith("backup-", StringComparison.Ordinal) &&
        name.EndsWith(".json", StringComparison.Ordinal);

    public async Task EnsureDailyBackupAsync(
        string accessToken,
        string compactJson,
        IReadOnlyList<DriveFileInfo> existingFiles,
        DateOnly? utcTodayOverride = null,
        CancellationToken ct = default)
    {
        var today = (utcTodayOverride ?? DateOnly.FromDateTime(DateTime.UtcNow)).ToString("yyyy-MM-dd");
        if (string.Equals(_settings.LastBackupDate, today, StringComparison.Ordinal))
        {
            return;
        }

        var backupName = $"backup-{today}.json";
        var existingToday = existingFiles.FirstOrDefault(f => string.Equals(f.Name, backupName, StringComparison.Ordinal));
        var uploaded = await _drive.UploadJsonFileAsync(accessToken, backupName, compactJson, existingToday?.Id, ct);

        // Key by unique Drive file ID (Drive appDataFolder allows duplicate filenames)
        var byId = new Dictionary<string, DriveFileInfo>(StringComparer.Ordinal);
        foreach (var f in existingFiles)
        {
            if (IsBackupFileName(f.Name))
            {
                byId[f.Id] = f;
            }
        }
        byId[uploaded.Id] = uploaded;

        // Prune oldest backups beyond configured retention count (1–30)
        int maxCount = _settings.BackupCount;
        var sortedAsc = byId.Values
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ThenBy(f => f.ModifiedTime ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(f => f.Id, StringComparer.Ordinal)
            .ToList();

        int excess = sortedAsc.Count - maxCount;
        for (int i = 0; i < excess; i++)
        {
            try
            {
                await _drive.DeleteFileAsync(accessToken, sortedAsc[i].Id, ct);
            }
            catch
            {
                // Best-effort pruning; do not fail sync if delete fails
            }
        }

        _settings.SetLastBackupDate(today);
    }

    public async Task<List<DriveFileInfo>> ListBackupsAsync(string accessToken, CancellationToken ct = default)
    {
        var files = await _drive.ListFilesAsync(accessToken, ct);
        return files
            .Where(f => IsBackupFileName(f.Name))
            .OrderByDescending(f => f.Name, StringComparer.Ordinal)
            .ThenByDescending(f => f.ModifiedTime ?? string.Empty, StringComparer.Ordinal)
            .ToList();
    }
}
