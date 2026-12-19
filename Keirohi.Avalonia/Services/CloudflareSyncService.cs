using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Keirohi_App.Helpers;
using Keirohi_App.Services;

namespace Keirohi.Avalonia.Services;

public sealed class CloudflareSyncPreferences
{
    public const string DefaultApiBaseUrl = "https://keirohi-sync.mks-keirohi.workers.dev";

    public string Provider { get; set; } = "cloudflare";

    public string ApiBaseUrl { get; set; } = DefaultApiBaseUrl;

    public string? Token { get; set; }

    public string? Email { get; set; }

    public string? Role { get; set; }

    public DateTimeOffset? LastSyncedAt { get; set; }

    public string? LastSyncedLocalContentHash { get; set; }

    public string? LastSyncedRemoteSha256 { get; set; }

    public bool? RememberLogin { get; set; }
}

public sealed class CloudflareUserRow
{
    public string Id { get; set; } = "";

    public string Email { get; set; } = "";

    public string Role { get; set; } = "";

    public int Disabled { get; set; }
}

internal static class CloudflareSyncService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static string FilePath =>
        Path.Combine(DataPersistenceStatusHelper.DataDirectory, "cloudflare-sync.json");

    private static CloudflareSyncPreferences? liveSession;

    public static CloudflareSyncPreferences Load()
    {
        var loaded = ReadFile();
        if (liveSession != null && !string.IsNullOrWhiteSpace(liveSession.Token))
        {
            loaded.Token = liveSession.Token;
            loaded.Email = liveSession.Email;
            loaded.Role = liveSession.Role;
            loaded.RememberLogin = liveSession.RememberLogin;
        }

        return loaded;
    }

    public static void Save(CloudflareSyncPreferences prefs)
    {
        liveSession = prefs;
        var disk = ReadFile();
        disk.Provider = prefs.Provider;
        disk.ApiBaseUrl = string.IsNullOrWhiteSpace(prefs.ApiBaseUrl)
            ? CloudflareSyncPreferences.DefaultApiBaseUrl
            : prefs.ApiBaseUrl;
        disk.Email = prefs.Email;
        disk.LastSyncedAt = prefs.LastSyncedAt;
        disk.LastSyncedLocalContentHash = prefs.LastSyncedLocalContentHash;
        disk.LastSyncedRemoteSha256 = prefs.LastSyncedRemoteSha256;
        disk.RememberLogin = prefs.RememberLogin;
        if (prefs.RememberLogin == false)
        {
            disk.Token = null;
            disk.Role = null;
        }
        else
        {
            disk.Token = prefs.Token;
            disk.Role = prefs.Role;
        }

        Directory.CreateDirectory(DataPersistenceStatusHelper.DataDirectory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(disk, JsonOptions));
    }

    private static CloudflareSyncPreferences ReadFile()
    {
        if (!File.Exists(FilePath))
        {
            return new CloudflareSyncPreferences();
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<CloudflareSyncPreferences>(File.ReadAllText(FilePath), JsonOptions)
                         ?? new CloudflareSyncPreferences();
            if (string.IsNullOrWhiteSpace(loaded.ApiBaseUrl))
            {
                loaded.ApiBaseUrl = CloudflareSyncPreferences.DefaultApiBaseUrl;
            }

            if (!string.IsNullOrWhiteSpace(loaded.Token) && loaded.RememberLogin is null)
            {
                loaded.RememberLogin = true;
            }

            return loaded;
        }
        catch
        {
            return new CloudflareSyncPreferences();
        }
    }

    public static bool IsGoogleSelected =>
        string.Equals(Load().Provider, "google", StringComparison.OrdinalIgnoreCase);

    public static void SaveProvider(string provider)
    {
        var prefs = Load();
        prefs.Provider = provider == "google" ? "google" : "cloudflare";
        Save(prefs);
    }

    public static void SaveApiBaseUrl(string url)
    {
        var prefs = Load();
        prefs.ApiBaseUrl = (url ?? "").Trim().TrimEnd('/');
        Save(prefs);
    }

    public static async Task<(bool Ok, string Message)> SetupAdminAsync(
        string email,
        string password,
        string setupToken,
        CancellationToken cancellationToken = default)
    {
        var prefs = Load();
        if (string.IsNullOrWhiteSpace(prefs.ApiBaseUrl))
        {
            return (false, "API の URL を入力してください。");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{prefs.ApiBaseUrl}/setup");
        request.Headers.TryAddWithoutValidation("X-Setup-Token", setupToken.Trim());
        request.Content = JsonContent(new { email, password });
        return await SendOkAsync(request, cancellationToken, "管理者を作成しました。続けてログインしてください。");
    }

    public static async Task<(bool Ok, string Message)> SignupAsync(
        string email,
        string password,
        bool rememberLogin,
        CancellationToken cancellationToken = default)
    {
        var prefs = Load();
        if (string.IsNullOrWhiteSpace(prefs.ApiBaseUrl))
        {
            return (false, "API の URL を入力してください。");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{prefs.ApiBaseUrl}/signup");
        request.Content = JsonContent(new { email, password });
        var (ok, body, error) = await SendAsync(request, cancellationToken);
        if (!ok)
        {
            return (false, error);
        }

        using var doc = JsonDocument.Parse(body);
        prefs.Token = doc.RootElement.GetProperty("token").GetString();
        prefs.Email = doc.RootElement.GetProperty("email").GetString();
        prefs.Role = doc.RootElement.GetProperty("role").GetString();
        prefs.RememberLogin = rememberLogin;
        Save(prefs);
        return (true, $"登録しました。\n{prefs.Email}");
    }

    public static async Task<(bool Ok, string Message)> LoginAsync(
        string email,
        string password,
        bool rememberLogin,
        CancellationToken cancellationToken = default)
    {
        var prefs = Load();
        if (string.IsNullOrWhiteSpace(prefs.ApiBaseUrl))
        {
            return (false, "API の URL を入力してください。");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{prefs.ApiBaseUrl}/login");
        request.Content = JsonContent(new { email, password });
        var (ok, body, error) = await SendAsync(request, cancellationToken);
        if (!ok)
        {
            return (false, error);
        }

        using var doc = JsonDocument.Parse(body);
        prefs.Token = doc.RootElement.GetProperty("token").GetString();
        prefs.Email = doc.RootElement.GetProperty("email").GetString();
        prefs.Role = doc.RootElement.GetProperty("role").GetString();
        prefs.RememberLogin = rememberLogin;
        Save(prefs);
        return (true, $"ログインしました。\n{prefs.Email}");
    }

    public static async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        var prefs = Load();
        if (!string.IsNullOrWhiteSpace(prefs.Token) && !string.IsNullOrWhiteSpace(prefs.ApiBaseUrl))
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{prefs.ApiBaseUrl}/logout");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", prefs.Token);
            try
            {
                using var response = await Http.SendAsync(request, cancellationToken);
            }
            catch
            {
                // ローカルのログアウトはサーバー到達に依存しない。
            }
        }

        prefs.Token = null;
        prefs.Email = null;
        prefs.Role = null;
        liveSession = null;
        Save(prefs);
    }

    public static async Task<GoogleDriveSyncPreview> InspectAsync(CancellationToken cancellationToken = default)
    {
        var prefs = Load();
        if (string.IsNullOrWhiteSpace(prefs.Token))
        {
            return new GoogleDriveSyncPreview { Message = "先に Cloudflare でログインしてください。" };
        }

        try
        {
            var meta = await GetMetaAsync(prefs, cancellationToken);
            var localJson = AppHost.State.BuildManualShareJson();
            var localHash = ManualShareContentHasher.ComputeHashFromShareJson(localJson);
            var resolution = ManualShareSyncDecision.Resolve(
                localHash,
                prefs.LastSyncedLocalContentHash,
                meta.Sha256,
                prefs.LastSyncedRemoteSha256);
            AppHost.State.RefreshDataLastWrittenFromDisk();
            return new GoogleDriveSyncPreview
            {
                Ok = true,
                RemoteExists = meta.Exists,
                DriveModifiedAt = meta.UpdatedAt,
                LocalDataWrittenAt = AppHost.State.DataLastWrittenAt,
                LastSyncedAt = prefs.LastSyncedAt,
                Hint = Describe(resolution),
            };
        }
        catch (Exception ex)
        {
            return new GoogleDriveSyncPreview { Message = ex.Message };
        }
    }

    public static async Task<GoogleDriveSyncResult> SyncAsync(
        CloudSyncConflictChoice? conflictResolution = null,
        CancellationToken cancellationToken = default)
    {
        var prefs = Load();
        if (string.IsNullOrWhiteSpace(prefs.Token))
        {
            return Fail("先に Cloudflare でログインしてください。");
        }

        try
        {
            var meta = await GetMetaAsync(prefs, cancellationToken);
            var localJson = AppHost.State.BuildManualShareJson();
            var localHash = ManualShareContentHasher.ComputeHashFromShareJson(localJson);
            var resolution = ManualShareSyncDecision.Resolve(
                localHash,
                prefs.LastSyncedLocalContentHash,
                meta.Sha256,
                prefs.LastSyncedRemoteSha256);

            if (resolution == ManualShareSyncResolution.ConflictBothChanged && conflictResolution is null)
            {
                return new GoogleDriveSyncResult
                {
                    Ok = false,
                    NeedsConflictChoice = true,
                    Message = "PC とクラウドの両方でデータが変更されています。どちらを残すか選んでください。",
                };
            }

            if (resolution == ManualShareSyncResolution.AlreadyUpToDate)
            {
                prefs.LastSyncedAt = DateTimeOffset.Now;
                Save(prefs);
                return new GoogleDriveSyncResult { Ok = true, Message = "クラウドと既に同期済みです。" };
            }

            var effective = resolution;
            if (resolution == ManualShareSyncResolution.ConflictBothChanged)
            {
                effective = conflictResolution == CloudSyncConflictChoice.PushLocal
                    ? ManualShareSyncResolution.Upload
                    : ManualShareSyncResolution.Download;
            }

            LocalDataSyncBackupService.CreatePreSyncBackup();

            if (effective == ManualShareSyncResolution.Download)
            {
                if (!meta.Exists)
                {
                    return Fail("クラウドに同期ファイルがありません。");
                }

                var downloaded = await GetFileAsync(prefs, cancellationToken);
                AppHost.State.ImportManualShareJson(downloaded);
                var hash = ManualShareContentHasher.ComputeHashFromShareJson(downloaded);
                prefs.LastSyncedLocalContentHash = hash;
                prefs.LastSyncedRemoteSha256 = meta.Sha256;
                prefs.LastSyncedAt = DateTimeOffset.Now;
                Save(prefs);
                return new GoogleDriveSyncResult
                {
                    Ok = true,
                    Reloaded = true,
                    Message = "クラウドからデータを取り込みました。",
                };
            }

            var uploaded = await PutFileAsync(prefs, localJson, cancellationToken);
            prefs.LastSyncedLocalContentHash = localHash;
            prefs.LastSyncedRemoteSha256 = uploaded;
            prefs.LastSyncedAt = DateTimeOffset.Now;
            Save(prefs);
            return new GoogleDriveSyncResult { Ok = true, Message = "クラウドにデータを送りました。" };
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    public static async Task<(bool Ok, string Message)> CreateUserAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        var prefs = RequireAdmin(out var error);
        if (prefs is null)
        {
            return (false, error);
        }

        using var request = Authed(prefs, HttpMethod.Post, "/admin/users");
        request.Content = JsonContent(new { email, password, role = "user" });
        return await SendOkAsync(request, cancellationToken, "ユーザーを追加しました。");
    }

    public static async Task<(bool Ok, string Message)> DisableUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var prefs = RequireAdmin(out var error);
        if (prefs is null)
        {
            return (false, error);
        }

        using var request = Authed(prefs, HttpMethod.Post, $"/admin/users/{userId}/disable");
        return await SendOkAsync(request, cancellationToken, "ユーザーを停止しました。");
    }

    public static async Task<(bool Ok, string Message)> ResetPasswordAsync(
        string userId,
        string password,
        CancellationToken cancellationToken = default)
    {
        var prefs = RequireAdmin(out var error);
        if (prefs is null)
        {
            return (false, error);
        }

        using var request = Authed(prefs, HttpMethod.Post, $"/admin/users/{userId}/password");
        request.Content = JsonContent(new { password });
        return await SendOkAsync(request, cancellationToken, "パスワードを再発行しました。");
    }

    public static async Task<IReadOnlyList<CloudflareUserRow>> ListUsersAsync(
        CancellationToken cancellationToken = default)
    {
        var prefs = Load();
        if (prefs.Role != "admin" || string.IsNullOrWhiteSpace(prefs.Token))
        {
            return [];
        }

        using var request = Authed(prefs, HttpMethod.Get, "/admin/users");
        var (ok, body, _) = await SendAsync(request, cancellationToken);
        if (!ok)
        {
            return [];
        }

        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("users", out var users))
        {
            return [];
        }

        return users.Deserialize<List<CloudflareUserRow>>(JsonOptions) ?? [];
    }

    private static CloudflareSyncPreferences? RequireAdmin(out string error)
    {
        var prefs = Load();
        if (prefs.Role != "admin" || string.IsNullOrWhiteSpace(prefs.Token))
        {
            error = "管理者でログインしてください。";
            return null;
        }

        error = "";
        return prefs;
    }

    private static async Task<(bool Exists, DateTimeOffset? UpdatedAt, string? Sha256)> GetMetaAsync(
        CloudflareSyncPreferences prefs,
        CancellationToken cancellationToken)
    {
        using var request = Authed(prefs, HttpMethod.Get, "/sync");
        var (ok, body, error) = await SendAsync(request, cancellationToken);
        if (!ok)
        {
            throw new InvalidOperationException(error);
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var exists = root.TryGetProperty("exists", out var existsEl) && existsEl.GetBoolean();
        DateTimeOffset? updated = null;
        if (root.TryGetProperty("updatedAt", out var at) && at.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(at.GetString(), out var parsed))
        {
            updated = parsed;
        }

        var sha = root.TryGetProperty("sha256", out var shaEl) && shaEl.ValueKind == JsonValueKind.String
            ? shaEl.GetString()
            : null;
        return (exists, updated, sha);
    }

    private static async Task<string> GetFileAsync(CloudflareSyncPreferences prefs, CancellationToken cancellationToken)
    {
        using var request = Authed(prefs, HttpMethod.Get, "/sync/file");
        using var response = await Http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(ReadError(text) ?? response.ReasonPhrase ?? "取得に失敗しました。");
        }

        return text;
    }

    private static async Task<string?> PutFileAsync(
        CloudflareSyncPreferences prefs,
        string json,
        CancellationToken cancellationToken)
    {
        using var request = Authed(prefs, HttpMethod.Put, "/sync");
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        var (ok, body, error) = await SendAsync(request, cancellationToken);
        if (!ok)
        {
            throw new InvalidOperationException(error);
        }

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("sha256", out var sha) ? sha.GetString() : null;
    }

    private static HttpRequestMessage Authed(CloudflareSyncPreferences prefs, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, $"{prefs.ApiBaseUrl}{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", prefs.Token);
        return request;
    }

    private static async Task<(bool Ok, string Message)> SendOkAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken,
        string success)
    {
        var (ok, _, error) = await SendAsync(request, cancellationToken);
        return ok ? (true, success) : (false, error);
    }

    private static async Task<(bool Ok, string Body, string Error)> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using var response = await Http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return (false, text, ReadError(text) ?? $"通信に失敗しました（{(int)response.StatusCode}）。");
        }

        return (true, text, "");
    }

    private static StringContent JsonContent(object body) =>
        new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static string? ReadError(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                return error.GetString();
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static string Describe(ManualShareSyncResolution resolution) =>
        resolution switch
        {
            ManualShareSyncResolution.Upload => "目安: 前回同期以降、この PC だけ内容が変わっています。",
            ManualShareSyncResolution.Download => "目安: 前回同期以降、クラウドだけ内容が変わっています。",
            ManualShareSyncResolution.ConflictBothChanged => "目安: PC とクラウドの両方が前回同期から変わっています。",
            ManualShareSyncResolution.AlreadyUpToDate => "目安: 前回同期した内容と同じです。",
            _ => "",
        };

    private static GoogleDriveSyncResult Fail(string message) =>
        new() { Ok = false, Message = message };
}
