using System.Net;
using Tally.Core.Models;
using Tally.Core.Persistence;
using Tally.Core.Stores;

namespace Tally.Core.Services;

public enum SyncState
{
    NotConfigured,
    Idle,
    Syncing,
    Synced,
    Error
}

public enum ConflictCheckOutcome
{
    None,
    SilentImported,
    ConflictDetected
}

public sealed record ConflictCheckResult(ConflictCheckOutcome Outcome, ExportedState? RemoteState = null);

public sealed class SyncCoordinator : IDisposable
{
    private const string CurrentFileName = "current.json";
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromSeconds(5);

    private readonly TallyDataService _data;
    private readonly SettingsStore _settings;
    private readonly GoogleOAuthService _oauth;
    private readonly GoogleDriveClient _drive;
    private readonly BackupManager _backups;

    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly object _timerLock = new();
    private Timer? _debounceTimer;
    private Timer? _syncedResetTimer;
    private bool _hasPendingDebouncedSync;
    private bool _suppressMutations;
    private string? _cachedCurrentFileId;

    public SyncState CurrentState { get; private set; }
    public string? LastError { get; private set; }

    public event Action<SyncState, string?>? StatusChanged;

    public SyncCoordinator(
        TallyDataService data,
        SettingsStore settings,
        GoogleOAuthService oauth,
        GoogleDriveClient drive,
        BackupManager backups)
    {
        _data = data;
        _settings = settings;
        _oauth = oauth;
        _drive = drive;
        _backups = backups;

        CurrentState = _settings.IsGoogleDriveConnected ? SyncState.Idle : SyncState.NotConfigured;
    }

    public void NotifyDataMutated()
    {
        if (_suppressMutations || !_settings.IsGoogleDriveConnected) return;

        lock (_timerLock)
        {
            _hasPendingDebouncedSync = true;
            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(_ => _ = PerformSyncAsync(), null, DebounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public void ResetCachedState()
    {
        _cachedCurrentFileId = null;
        lock (_timerLock)
        {
            _hasPendingDebouncedSync = false;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
        SetStatus(_settings.IsGoogleDriveConnected ? SyncState.Idle : SyncState.NotConfigured, null);
    }

    public async Task<bool> PerformSyncAsync(CancellationToken ct = default)
    {
        if (!_settings.IsGoogleDriveConnected)
        {
            SetStatus(SyncState.NotConfigured, null);
            return false;
        }

        lock (_timerLock)
        {
            _hasPendingDebouncedSync = false;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }

        await _syncLock.WaitAsync(ct);
        try
        {
            var localState = _data.BuildExportedState(includeSensitiveSettings: false);
            if (StateSerializer.IsEmptyState(localState))
            {
                // Empty-state guard: NEVER overwrite Drive with empty local data
                SetStatus(SyncState.Idle, null);
                return false;
            }

            SetStatus(SyncState.Syncing, null);
            var accessToken = await _oauth.GetValidAccessTokenAsync(ct);

            var files = await _drive.ListFilesAsync(accessToken, ct);
            if (string.IsNullOrWhiteSpace(_cachedCurrentFileId))
            {
                _cachedCurrentFileId = files.FirstOrDefault(f => string.Equals(f.Name, CurrentFileName, StringComparison.Ordinal))?.Id;
            }

            var compactJson = StateSerializer.Serialize(localState, indented: false);
            var uploaded = await _drive.UploadJsonFileAsync(accessToken, CurrentFileName, compactJson, _cachedCurrentFileId, ct);
            _cachedCurrentFileId = uploaded.Id;

            await _backups.EnsureDailyBackupAsync(accessToken, compactJson, files, null, ct);

            _settings.SetLastSyncedAt(localState.ExportedAt);
            SetStatus(SyncState.Synced, null);

            lock (_timerLock)
            {
                _syncedResetTimer?.Dispose();
                _syncedResetTimer = new Timer(_ =>
                {
                    if (CurrentState == SyncState.Synced)
                        SetStatus(SyncState.Idle, null);
                }, null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
            }

            return true;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            _cachedCurrentFileId = null;
            SetStatus(SyncState.Error, "Google Drive authorization expired. Reconnect in Settings.");
            return false;
        }
        catch (Exception ex)
        {
            SetStatus(SyncState.Error, ex.Message);
            return false;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<ConflictCheckResult> CheckStartupConflictAsync(CancellationToken ct = default)
    {
        if (!_settings.IsGoogleDriveConnected)
        {
            SetStatus(SyncState.NotConfigured, null);
            return new ConflictCheckResult(ConflictCheckOutcome.None);
        }

        await _syncLock.WaitAsync(ct);
        try
        {
            SetStatus(SyncState.Syncing, null);
            var accessToken = await _oauth.GetValidAccessTokenAsync(ct);
            var files = await _drive.ListFilesAsync(accessToken, ct);
            var currentFile = files.FirstOrDefault(f => string.Equals(f.Name, CurrentFileName, StringComparison.Ordinal));

            if (currentFile is null)
            {
                SetStatus(SyncState.Idle, null);
                return new ConflictCheckResult(ConflictCheckOutcome.None);
            }

            _cachedCurrentFileId = currentFile.Id;
            var remoteJson = await _drive.DownloadFileAsync(accessToken, currentFile.Id, ct);
            var remoteState = StateSerializer.Deserialize(remoteJson);

            var localState = _data.BuildExportedState(includeSensitiveSettings: false);
            if (StateSerializer.IsEmptyState(localState))
            {
                await ImportRemoteWithoutTriggeringSyncAsync(remoteState, ct);
                SetStatus(SyncState.Synced, null);
                return new ConflictCheckResult(ConflictCheckOutcome.SilentImported, remoteState);
            }

            var lastSynced = _settings.LastSyncedAt;
            if (string.IsNullOrWhiteSpace(lastSynced) ||
                string.CompareOrdinal(remoteState.ExportedAt, lastSynced) > 0)
            {
                SetStatus(SyncState.Idle, null);
                return new ConflictCheckResult(ConflictCheckOutcome.ConflictDetected, remoteState);
            }

            SetStatus(SyncState.Idle, null);
            return new ConflictCheckResult(ConflictCheckOutcome.None);
        }
        catch (Exception ex)
        {
            SetStatus(SyncState.Error, ex.Message);
            return new ConflictCheckResult(ConflictCheckOutcome.None);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task ResolveConflictUseRemoteAsync(ExportedState remoteState, CancellationToken ct = default)
    {
        await ImportRemoteWithoutTriggeringSyncAsync(remoteState, ct);
        SetStatus(SyncState.Synced, null);
    }

    public async Task ResolveConflictKeepLocalAsync(string remoteExportedAt, CancellationToken ct = default)
    {
        _settings.SetLastSyncedAt(remoteExportedAt);
        await PerformSyncAsync(ct);
    }

    public async Task<List<DriveFileInfo>> ListBackupsAsync(CancellationToken ct = default)
    {
        var token = await _oauth.GetValidAccessTokenAsync(ct);
        return await _backups.ListBackupsAsync(token, ct);
    }

    public async Task RestoreBackupAsync(DriveFileInfo backupFile, CancellationToken ct = default)
    {
        var token = await _oauth.GetValidAccessTokenAsync(ct);
        var json = await _drive.DownloadFileAsync(token, backupFile.Id, ct);
        var state = StateSerializer.Deserialize(json);
        await ImportRemoteWithoutTriggeringSyncAsync(state, ct);
        // Trigger sync after restore so current.json reflects restored state
        await PerformSyncAsync(ct);
    }

    public async Task FlushPendingSyncOnCloseAsync(TimeSpan timeout)
    {
        bool pending;
        lock (_timerLock)
        {
            pending = _hasPendingDebouncedSync;
            _hasPendingDebouncedSync = false;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }

        if (!pending || !_settings.IsGoogleDriveConnected) return;

        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await PerformSyncAsync(cts.Token);
        }
        catch
        {
            // Never hang app shutdown if offline
        }
    }

    private async Task ImportRemoteWithoutTriggeringSyncAsync(ExportedState remoteState, CancellationToken ct)
    {
        _suppressMutations = true;
        try
        {
            await _data.ImportFullStateAsync(remoteState, ct);
            _settings.SetLastSyncedAt(remoteState.ExportedAt);
        }
        finally
        {
            _suppressMutations = false;
        }
    }

    private void SetStatus(SyncState state, string? error)
    {
        CurrentState = state;
        LastError = error;
        StatusChanged?.Invoke(state, error);
    }

    public void Dispose()
    {
        lock (_timerLock)
        {
            _debounceTimer?.Dispose();
            _syncedResetTimer?.Dispose();
        }
        _syncLock.Dispose();
    }
}
