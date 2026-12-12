using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Tally.Core.Services;

public sealed record DriveFileInfo(
    string Id,
    string Name,
    string? ModifiedTime,
    long Size);

public sealed class GoogleDriveClient
{
    private const string FilesApiUrl = "https://www.googleapis.com/drive/v3/files";
    private const string UploadApiUrl = "https://www.googleapis.com/upload/drive/v3/files";
    private const string MultipartBoundary = "drive_sync_boundary";

    private readonly HttpClient _http;

    public GoogleDriveClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient();
    }

    public async Task<List<DriveFileInfo>> ListFilesAsync(string accessToken, CancellationToken ct = default)
    {
        var url = $"{FilesApiUrl}?spaces=appDataFolder&fields=files(id,name,modifiedTime,size)&pageSize=100&orderBy=name";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var result = new List<DriveFileInfo>();
        if (doc.RootElement.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in files.EnumerateArray())
            {
                var id = f.GetProperty("id").GetString() ?? string.Empty;
                var name = f.GetProperty("name").GetString() ?? string.Empty;
                var mod = f.TryGetProperty("modifiedTime", out var mt) && mt.ValueKind == JsonValueKind.String
                    ? mt.GetString()
                    : null;
                long size = 0;
                if (f.TryGetProperty("size", out var sz))
                {
                    if (sz.ValueKind == JsonValueKind.String && long.TryParse(sz.GetString(), out var parsed))
                        size = parsed;
                    else if (sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out var num))
                        size = num;
                }
                result.Add(new DriveFileInfo(id, name, mod, size));
            }
        }

        return result;
    }

    public async Task<DriveFileInfo> UploadJsonFileAsync(
        string accessToken,
        string fileName,
        string compactJson,
        string? existingFileId = null,
        CancellationToken ct = default)
    {
        HttpRequestMessage req;

        if (!string.IsNullOrWhiteSpace(existingFileId))
        {
            var url = $"{UploadApiUrl}/{Uri.EscapeDataString(existingFileId)}?uploadType=media&fields=id,name,modifiedTime";
            req = new HttpRequestMessage(HttpMethod.Patch, url)
            {
                Content = new StringContent(compactJson, Encoding.UTF8, "application/json")
            };
        }
        else
        {
            var url = $"{UploadApiUrl}?uploadType=multipart&fields=id,name,modifiedTime";
            var metadataJson = JsonSerializer.Serialize(new
            {
                name = fileName,
                parents = new[] { "appDataFolder" }
            });

            var body = new StringBuilder();
            body.Append("--").Append(MultipartBoundary).Append("\r\n");
            body.Append("Content-Type: application/json; charset=UTF-8\r\n\r\n");
            body.Append(metadataJson).Append("\r\n");
            body.Append("--").Append(MultipartBoundary).Append("\r\n");
            body.Append("Content-Type: application/json\r\n\r\n");
            body.Append(compactJson).Append("\r\n");
            body.Append("--").Append(MultipartBoundary).Append("--\r\n");

            var content = new StringContent(body.ToString(), Encoding.UTF8);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; boundary={MultipartBoundary}");
            req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        }

        using (req)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;
            return new DriveFileInfo(
                root.GetProperty("id").GetString() ?? existingFileId ?? string.Empty,
                root.TryGetProperty("name", out var n) ? n.GetString() ?? fileName : fileName,
                root.TryGetProperty("modifiedTime", out var mt) ? mt.GetString() : null,
                Encoding.UTF8.GetByteCount(compactJson));
        }
    }

    public async Task<string> DownloadFileAsync(string accessToken, string fileId, CancellationToken ct = default)
    {
        var url = $"{FilesApiUrl}/{Uri.EscapeDataString(fileId)}?alt=media";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public async Task DeleteFileAsync(string accessToken, string fileId, CancellationToken ct = default)
    {
        var url = $"{FilesApiUrl}/{Uri.EscapeDataString(fileId)}";
        using var req = new HttpRequestMessage(HttpMethod.Delete, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
    }
}
