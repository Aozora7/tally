using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tally.Core.Stores;

namespace Tally.Core.Services;

public sealed class GoogleOAuthService
{
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string DriveAppDataScope = "https://www.googleapis.com/auth/drive.appdata";

    private const string SuccessHtml = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <title>Tally — Authentication Complete</title>
          <style>
            body { margin: 0; font-family: Inter, -apple-system, Segoe UI, sans-serif; background: #1a1b1e; color: #c1c2c5; display: flex; align-items: center; justify-content: center; height: 100vh; }
            .card { background: #25262b; border: 1px solid #373a40; border-radius: 10px; padding: 32px 40px; text-align: center; max-width: 420px; }
            h1 { margin: 0 0 12px; font-size: 20px; color: #52c478; }
            p { margin: 0; font-size: 14px; color: #909296; }
          </style>
        </head>
        <body>
          <div class="card">
            <h1>Authentication Complete</h1>
            <p>You can close this tab and return to Tally.</p>
          </div>
        </body>
        </html>
        """;

    private readonly SettingsStore _settings;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private readonly object _authLock = new();
    private CancellationTokenSource? _activeAuthCts;

    public GoogleOAuthService(SettingsStore settings, HttpClient? httpClient = null)
    {
        _settings = settings;
        _http = httpClient ?? new HttpClient();
    }

    public void CancelAuthentication()
    {
        lock (_authLock)
        {
            _activeAuthCts?.Cancel();
        }
    }

    public async Task AuthenticateAsync(CancellationToken ct = default)
    {
        var clientId = _settings.GoogleClientId;
        var clientSecret = _settings.GoogleClientSecret;
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            throw new InvalidOperationException("Google OAuth Client ID and Client Secret must be configured first.");
        }

        CancellationTokenSource authCts;
        lock (_authLock)
        {
            _activeAuthCts?.Cancel();
            _activeAuthCts?.Dispose();
            authCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            authCts.CancelAfter(TimeSpan.FromMinutes(5));
            _activeAuthCts = authCts;
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string redirectUri = $"http://127.0.0.1:{port}";
        string state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        var authUrl = $"{AuthEndpoint}" +
                      $"?client_id={Uri.EscapeDataString(clientId)}" +
                      $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                      $"&response_type=code" +
                      $"&scope={Uri.EscapeDataString(DriveAppDataScope)}" +
                      $"&access_type=offline" +
                      $"&prompt=consent" +
                      $"&state={Uri.EscapeDataString(state)}";

        Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        string code;
        try
        {
            code = await WaitForCallbackCodeAsync(listener, state, authCts.Token).ConfigureAwait(false);
        }
        finally
        {
            listener.Stop();
            lock (_authLock)
            {
                if (ReferenceEquals(_activeAuthCts, authCts))
                {
                    _activeAuthCts = null;
                }
            }
            authCts.Dispose();
        }

        await ExchangeCodeForTokensAsync(code, clientId, clientSecret, redirectUri, ct).ConfigureAwait(false);
    }

    private static async Task<string> WaitForCallbackCodeAsync(TcpListener listener, string expectedState, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            await using var stream = client.GetStream();
            var buffer = new byte[8192];
            int bytesRead = await stream.ReadAsync(buffer, ct);
            if (bytesRead <= 0) continue;

            var requestText = Encoding.UTF8.GetString(buffer, 0, bytesRead);
            var firstLine = requestText.Split("\r\n", StringSplitOptions.None)[0];
            var parts = firstLine.Split(' ');
            if (parts.Length < 2) continue;

            var target = parts[1];
            if (target.StartsWith("/favicon.ico", StringComparison.OrdinalIgnoreCase))
            {
                await WriteHttpResponseAsync(stream, "404 Not Found", "text/plain", "", ct);
                continue;
            }

            var query = ParseQueryString(target);
            if (query.TryGetValue("error", out var oauthError))
            {
                await WriteHttpResponseAsync(stream, "200 OK", "text/html; charset=utf-8",
                    $"<html><body style='background:#1a1b1e;color:#e06666;font-family:sans-serif;padding:40px'>Authentication failed: {WebUtility.HtmlEncode(oauthError)}</body></html>", ct);
                throw new InvalidOperationException($"Google OAuth error: {oauthError}");
            }

            if (!query.TryGetValue("state", out var returnedState) ||
                !string.Equals(returnedState, expectedState, StringComparison.Ordinal))
            {
                await WriteHttpResponseAsync(stream, "400 Bad Request", "text/plain", "Invalid OAuth state.", ct);
                throw new InvalidOperationException("OAuth state mismatch.");
            }

            if (!query.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
            {
                await WriteHttpResponseAsync(stream, "400 Bad Request", "text/plain", "Missing authorization code.", ct);
                throw new InvalidOperationException("Missing OAuth authorization code.");
            }

            await WriteHttpResponseAsync(stream, "200 OK", "text/html; charset=utf-8", SuccessHtml, ct);
            return code;
        }
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, string status, string contentType, string body, CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct);
        await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    private static Dictionary<string, string> ParseQueryString(string target)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        int qIdx = target.IndexOf('?');
        if (qIdx < 0 || qIdx + 1 >= target.Length) return result;

        var qs = target[(qIdx + 1)..];
        foreach (var pair in qs.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(kv[0]);
            var val = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : string.Empty;
            result[key] = val;
        }
        return result;
    }

    private async Task ExchangeCodeForTokensAsync(
        string code,
        string clientId,
        string clientSecret,
        string redirectUri,
        CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["redirect_uri"] = redirectUri
        });

        using var resp = await _http.PostAsync(TokenEndpoint, form, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Token exchange failed ({(int)resp.StatusCode}): {body}");
        }

        StoreTokenResponse(body);
    }

    public async Task<string> GetValidAccessTokenAsync(CancellationToken ct = default)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            var cachedToken = _settings.GoogleAccessToken;
            var expiresRaw = _settings.GoogleTokenExpiresAt;
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            if (!string.IsNullOrWhiteSpace(cachedToken) &&
                long.TryParse(expiresRaw, out var expiresAtMs) &&
                nowMs < expiresAtMs - 60_000)
            {
                return cachedToken;
            }

            var refreshToken = _settings.GoogleRefreshToken;
            var clientId = _settings.GoogleClientId;
            var clientSecret = _settings.GoogleClientSecret;

            if (string.IsNullOrWhiteSpace(refreshToken) ||
                string.IsNullOrWhiteSpace(clientId) ||
                string.IsNullOrWhiteSpace(clientSecret))
            {
                throw new InvalidOperationException("Google Drive is not connected or credentials are missing.");
            }

            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret
            });

            using var resp = await _http.PostAsync(TokenEndpoint, form, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Token refresh failed ({(int)resp.StatusCode}): {body}");
            }

            return StoreTokenResponse(body);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    public void Disconnect()
    {
        _settings.ClearGoogleTokens();
    }

    private string StoreTokenResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var accessToken = root.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException("Token response missing access_token.");
        var refreshToken = root.TryGetProperty("refresh_token", out var rt) && rt.ValueKind == JsonValueKind.String
            ? rt.GetString()
            : null;
        long expiresIn = root.TryGetProperty("expires_in", out var ei) && ei.TryGetInt64(out var sec)
            ? sec
            : 3600;

        long expiresAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + expiresIn * 1000L;
        _settings.SetGoogleTokens(accessToken, refreshToken, expiresAtMs);
        return accessToken;
    }
}
