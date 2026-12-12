using System.Net;
using System.Text;
using Tally.Core.Models;
using Tally.Core.Persistence;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.Tests;

public sealed class SyncServiceTests : IDisposable
{
    private readonly string _tempDir;

    public SyncServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "tally-sync-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch { }
    }

    private sealed class MockHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;
        public List<(HttpMethod Method, string Url, string? ContentType, string? Body)> Requests { get; } = [];

        public MockHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : null;
            Requests.Add((request.Method, request.RequestUri!.ToString(), request.Content?.Headers.ContentType?.ToString(), body));
            return await _handler(request);
        }
    }

    private (TallyDataService Data, SqliteWriteQueue Queue, SyncCoordinator Sync, MockHttpHandler Http) CreateSyncHarness(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
    {
        var dbPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.db");
        var db = new TallyDatabase(dbPath);
        var queue = new SqliteWriteQueue(db);
        var settings = new SettingsStore(queue);
        var finance = new FinanceStore(queue);
        var securities = new SecuritiesStore(queue);
        var data = new TallyDataService(queue, settings, finance, securities);

        var mockHandler = new MockHttpHandler(handler);
        var httpClient = new HttpClient(mockHandler);
        var oauth = new GoogleOAuthService(settings, httpClient);
        var drive = new GoogleDriveClient(httpClient);
        var backups = new BackupManager(drive, settings);
        var sync = new SyncCoordinator(data, settings, oauth, drive, backups);

        return (data, queue, sync, mockHandler);
    }

    private static void ConfigureConnectedTokens(SettingsStore settings)
    {
        settings.SetGoogleCredentials("cid", "csec");
        long futureMs = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
        settings.SetGoogleTokens("valid-access-token", "valid-refresh-token", futureMs);
    }

    [Fact]
    public async Task GoogleDriveClient_UploadsMultipartOnCreate_AndMediaPatchOnUpdate()
    {
        var handler = new MockHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"id":"file-123","name":"current.json","modifiedTime":"2026-06-01T00:00:00Z"}""", Encoding.UTF8, "application/json")
        }));
        var client = new GoogleDriveClient(new HttpClient(handler));

        var created = await client.UploadJsonFileAsync("tok", "current.json", """{"version":3}""", existingFileId: null);
        Assert.Equal("file-123", created.Id);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Contains("multipart/related; boundary=drive_sync_boundary", handler.Requests[0].ContentType);
        Assert.Contains("appDataFolder", handler.Requests[0].Body);
        Assert.Contains("""{"version":3}""", handler.Requests[0].Body);

        var updated = await client.UploadJsonFileAsync("tok", "current.json", """{"version":3}""", existingFileId: "file-123");
        Assert.Equal("file-123", updated.Id);
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.Contains("uploadType=media", handler.Requests[1].Url);
    }

    [Fact]
    public async Task SyncCoordinator_EmptyStateGuard_NeverUploadsEmptyLocalState()
    {
        var (data, queue, sync, http) = CreateSyncHarness(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") }));
        await using var _ = queue;
        await data.LoadAllAsync();
        ConfigureConnectedTokens(data.Settings);

        bool synced = await sync.PerformSyncAsync();
        Assert.False(synced);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task SyncCoordinator_UploadsCurrentAndRotatesOldBackups()
    {
        var deletedIds = new List<string>();
        var (data, queue, sync, http) = CreateSyncHarness(req =>
        {
            var url = req.RequestUri!.ToString();
            if (req.Method == HttpMethod.Get && url.Contains("spaces=appDataFolder"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                    {
                      "files": [
                        { "id": "cur-id", "name": "current.json", "size": "100" },
                        { "id": "b1", "name": "backup-2026-01-01.json", "size": "100" },
                        { "id": "b2", "name": "backup-2026-01-02.json", "size": "100" },
                        { "id": "b3", "name": "backup-2026-01-03.json", "size": "100" }
                      ]
                    }
                    """, Encoding.UTF8, "application/json")
                });
            }

            if (req.Method == HttpMethod.Delete)
            {
                deletedIds.Add(url.Split('/').Last());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"new-backup-id","name":"backup-today.json"}""", Encoding.UTF8, "application/json")
            });
        });

        await using var _ = queue;
        await data.LoadAllAsync();
        ConfigureConnectedTokens(data.Settings);
        data.Settings.SetBackupCount(2);
        data.Finance.AddAccount("Checking", isDefault: true);

        bool synced = await sync.PerformSyncAsync();
        Assert.True(synced);
        // Should have updated current.json (PATCH), created today's backup (POST), and deleted 2 oldest backups (b1, b2)
        Assert.Contains(http.Requests, r => r.Method == HttpMethod.Patch && r.Url.Contains("cur-id"));
        Assert.Contains(http.Requests, r => r.Method == HttpMethod.Post && r.Body!.Contains("backup-"));
        Assert.Equal(2, deletedIds.Count);
        Assert.Contains("b1", deletedIds);
        Assert.Contains("b2", deletedIds);
    }

    [Fact]
    public async Task SyncCoordinator_StartupConflictCheck_SilentImportsWhenEmpty_AndDetectsConflictWhenNewer()
    {
        var remoteState = new ExportedState
        {
            Version = 3,
            ExportedAt = "2026-08-01T12:00:00.000Z",
            Accounts = [new Account { Id = "a1", Name = "Remote Bank", IsDefault = true }],
            Categories = [new Category { Id = "c1", Name = "Food", Type = CategoryType.Cyclical, SortOrder = 0 }]
        };
        var remoteJson = StateSerializer.Serialize(remoteState, indented: false);

        var (data, queue, sync, _) = CreateSyncHarness(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("spaces=appDataFolder"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"files":[{"id":"cur-1","name":"current.json"}]}""", Encoding.UTF8, "application/json")
                });
            }
            if (url.Contains("alt=media"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(remoteJson, Encoding.UTF8, "application/json")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        });

        await using var _ = queue;
        await data.LoadAllAsync();
        ConfigureConnectedTokens(data.Settings);

        // 1. Local empty -> silent import
        var res1 = await sync.CheckStartupConflictAsync();
        Assert.Equal(ConflictCheckOutcome.SilentImported, res1.Outcome);
        Assert.Single(data.Finance.Accounts);
        Assert.Equal("Remote Bank", data.Finance.Accounts[0].Name);
        Assert.Equal("2026-08-01T12:00:00.000Z", data.Settings.LastSyncedAt);

        // 2. Local non-empty with older lastSyncedAt -> conflict detected
        data.Settings.SetLastSyncedAt("2026-07-01T00:00:00.000Z");
        var res2 = await sync.CheckStartupConflictAsync();
        Assert.Equal(ConflictCheckOutcome.ConflictDetected, res2.Outcome);
        Assert.NotNull(res2.RemoteState);
    }

    [Fact]
    public async Task BackupManager_HandlesDuplicateFilenamesInDriveWithoutCrashing()
    {
        var deletedIds = new List<string>();
        var (data, queue, sync, _) = CreateSyncHarness(req =>
        {
            var url = req.RequestUri!.ToString();
            if (req.Method == HttpMethod.Get && url.Contains("spaces=appDataFolder"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                    {
                      "files": [
                        { "id": "cur-id", "name": "current.json", "size": "100" },
                        { "id": "dup-1", "name": "backup-2026-11-05.json", "modifiedTime": "2026-11-05T10:00:00Z", "size": "100" },
                        { "id": "dup-2", "name": "backup-2026-11-05.json", "modifiedTime": "2026-11-05T12:00:00Z", "size": "100" },
                        { "id": "b-3", "name": "backup-2026-11-06.json", "modifiedTime": "2026-11-06T10:00:00Z", "size": "100" }
                      ]
                    }
                    """, Encoding.UTF8, "application/json")
                });
            }

            if (req.Method == HttpMethod.Delete)
            {
                deletedIds.Add(url.Split('/').Last());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"new-today","name":"backup-2026-12-12.json"}""", Encoding.UTF8, "application/json")
            });
        });

        await using var _ = queue;
        await data.LoadAllAsync();
        ConfigureConnectedTokens(data.Settings);
        data.Settings.SetBackupCount(2);
        data.Finance.AddAccount("Checking", isDefault: true);

        bool synced = await sync.PerformSyncAsync();
        Assert.True(synced);
        Assert.Equal(2, deletedIds.Count);
        Assert.Contains("dup-1", deletedIds);
        Assert.Contains("dup-2", deletedIds);
    }
}
