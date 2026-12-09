using System.Reflection;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using DriveFile = Google.Apis.Drive.v3.Data.File;
using Google.Apis.Util.Store;
using Keirohi_App.Helpers;
using Keirohi_App.Services;

namespace Keirohi.Avalonia.Services;

public sealed class GoogleDriveSyncResult
{
    public bool Ok { get; init; }

    public string Message { get; init; } = "";

    public bool Reloaded { get; init; }

    public bool NeedsConflictChoice { get; init; }
}

public sealed class GoogleDriveSyncPreview
{
    public bool Ok { get; init; }

    public string Message { get; init; } = "";

    public bool RemoteExists { get; init; }

    public DateTimeOffset? DriveModifiedAt { get; init; }

    public DateTimeOffset? LocalDataWrittenAt { get; init; }

    public DateTimeOffset? LastSyncedAt { get; init; }

    public string Hint { get; init; } = "";
}

internal static class GoogleDriveSyncService
{
    private const string ApplicationName = "Keirohi";

    private const string BundledClientResourceName = "Keirohi.Avalonia.Assets.google-oauth-client.json";

    private static readonly string[] Scopes = [DriveService.Scope.DriveFile];

    public static string ClientSecretsPath =>
        Path.Combine(DataPersistenceStatusHelper.DataDirectory, "google-oauth-client.json");

    public static string TokenStorePath =>
        Path.Combine(DataPersistenceStatusHelper.DataDirectory, "google-oauth-tokens");

    public static bool HasUserClient => File.Exists(ClientSecretsPath);

    public static bool HasBundledClient =>
        Assembly.GetExecutingAssembly().GetManifestResourceNames()
            .Contains(BundledClientResourceName);

    public static bool IsUsingBundledClient => !HasUserClient && HasBundledClient;

    public static bool IsClientConfigured => HasUserClient || HasBundledClient;

    public static async Task<(bool Ok, string Message)> SignInAsync(CancellationToken cancellationToken = default)
    {
        if (!IsClientConfigured)
        {
            return (false, $"OAuth クライアント JSON がありません。\n{ClientSecretsPath}\nに Google Cloud のデスクトップ用クライアントを配置するか、設定画面から取り込んでください（docs/google-drive-setup.md 参照）。");
        }

        try
        {
            var service = await CreateDriveServiceAsync(cancellationToken);
            var prefs = DriveSyncPreferencesStore.Load();
            prefs.Connected = true;
            prefs.AccountEmail = await TryGetAccountEmailAsync(service, cancellationToken);
            DriveSyncPreferencesStore.Save(prefs);
            var emailNote = string.IsNullOrWhiteSpace(prefs.AccountEmail)
                ? ""
                : $"\n{prefs.AccountEmail}";
            return (true, $"Google アカウントでログインしました。{emailNote}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static Task SignOutAsync()
    {
        if (Directory.Exists(TokenStorePath))
        {
            Directory.Delete(TokenStorePath, true);
        }

        var prefs = DriveSyncPreferencesStore.Load();
        prefs.Connected = false;
        prefs.FolderId = "";
        prefs.SyncFileId = "";
        prefs.AccountEmail = null;
        DriveSyncPreferencesStore.Save(prefs);
        return Task.CompletedTask;
    }

    public static void SaveFolderName(string folderName)
    {
        var prefs = DriveSyncPreferencesStore.Load();
        prefs.FolderName = string.IsNullOrWhiteSpace(folderName) ? "通勤経路費" : folderName.Trim();
        prefs.FolderId = "";
        DriveSyncPreferencesStore.Save(prefs);
    }

    public static async Task<GoogleDriveSyncPreview> InspectAsync(CancellationToken cancellationToken = default)
    {
        if (!IsClientConfigured)
        {
            return new GoogleDriveSyncPreview { Message = "OAuth クライアント JSON が未設定です。" };
        }

        var prefs = DriveSyncPreferencesStore.Load();
        if (!prefs.Connected)
        {
            return new GoogleDriveSyncPreview { Message = "先に Google でログインしてください。" };
        }

        try
        {
            var service = await CreateDriveServiceAsync(cancellationToken);
            await EnsureAccountEmailSavedAsync(service, prefs, cancellationToken);
            var folderId = await ResolveFolderIdAsync(service, prefs, cancellationToken);
            prefs.FolderId = folderId;
            DriveSyncPreferencesStore.Save(prefs);

            var remote = await FindSyncFileAsync(service, folderId, prefs, cancellationToken);
            var localJson = AppHost.State.BuildManualShareJson();
            var localHash = ManualShareContentHasher.ComputeHashFromShareJson(localJson);
            var resolution = ManualShareSyncDecision.Resolve(
                localHash,
                prefs.LastSyncedLocalContentHash,
                remote?.Md5Checksum,
                prefs.LastSyncedRemoteMd5);
            AppHost.State.RefreshDataLastWrittenFromDisk();

            return new GoogleDriveSyncPreview
            {
                Ok = true,
                RemoteExists = !string.IsNullOrWhiteSpace(remote?.Id),
                DriveModifiedAt = remote?.ModifiedTimeDateTimeOffset,
                LocalDataWrittenAt = AppHost.State.DataLastWrittenAt,
                LastSyncedAt = prefs.LastSyncedAt,
                Hint = DescribeResolution(resolution),
            };
        }
        catch (Exception ex)
        {
            return new GoogleDriveSyncPreview { Message = ex.Message };
        }
    }

    public static async Task<GoogleDriveSyncResult> SyncAsync(
        CloudSyncConflictChoice? conflictResolution = null,
        bool forceDirection = false,
        CancellationToken cancellationToken = default)
    {
        if (!IsClientConfigured)
        {
            return Fail("OAuth クライアント JSON が未設定です。");
        }

        var prefs = DriveSyncPreferencesStore.Load();
        if (!prefs.Connected)
        {
            return Fail("先に Google でログインしてください。");
        }

        if (string.IsNullOrWhiteSpace(prefs.FolderName))
        {
            prefs.FolderName = "通勤経路費";
            DriveSyncPreferencesStore.Save(prefs);
        }

        LocalDataSyncBackupService.CreatePreSyncBackup();

        try
        {
            var service = await CreateDriveServiceAsync(cancellationToken);
            await EnsureAccountEmailSavedAsync(service, prefs, cancellationToken);
            var folderId = await ResolveFolderIdAsync(service, prefs, cancellationToken);
            prefs.FolderId = folderId;
            DriveSyncPreferencesStore.Save(prefs);

            var remote = await FindSyncFileAsync(service, folderId, prefs, cancellationToken);
            var localJson = AppHost.State.BuildManualShareJson();
            var localHash = ManualShareContentHasher.ComputeHashFromShareJson(localJson);
            var remoteMd5 = remote?.Md5Checksum;

            var resolution = ManualShareSyncDecision.Resolve(
                localHash,
                prefs.LastSyncedLocalContentHash,
                remoteMd5,
                prefs.LastSyncedRemoteMd5);

            ManualShareSyncResolution effective;
            if (forceDirection)
            {
                if (conflictResolution is null)
                {
                    return Fail("同期の方向が指定されていません。");
                }

                effective = conflictResolution == CloudSyncConflictChoice.PushLocal
                    ? ManualShareSyncResolution.Upload
                    : ManualShareSyncResolution.Download;
            }
            else if (resolution == ManualShareSyncResolution.ConflictBothChanged && conflictResolution is null)
            {
                return new GoogleDriveSyncResult
                {
                    Ok = false,
                    NeedsConflictChoice = true,
                    Message = "PC と Drive の両方でデータが変更されています。どちらを残すか選んでください。",
                };
            }
            else if (resolution == ManualShareSyncResolution.AlreadyUpToDate)
            {
                prefs.LastSyncedAt = DateTimeOffset.Now;
                DriveSyncPreferencesStore.Save(prefs);
                return new GoogleDriveSyncResult { Ok = true, Message = "Drive と既に同期済みです。" };
            }
            else
            {
                effective = resolution;
                if (resolution == ManualShareSyncResolution.ConflictBothChanged)
                {
                    effective = conflictResolution == CloudSyncConflictChoice.PushLocal
                        ? ManualShareSyncResolution.Upload
                        : ManualShareSyncResolution.Download;
                }
            }

            if (effective == ManualShareSyncResolution.Download)
            {
                if (remote?.Id is not { Length: > 0 } fileId)
                {
                    return Fail("Drive に同期ファイルがありません。");
                }

                var downloaded = await DownloadTextAsync(service, fileId, cancellationToken);
                AppHost.State.ImportManualShareJson(downloaded);
                var hash = ManualShareContentHasher.ComputeHashFromShareJson(downloaded);
                UpdateSyncMarkers(prefs, hash, remote.Md5Checksum, fileId);
                prefs.LastSyncedAt = DateTimeOffset.Now;
                DriveSyncPreferencesStore.Save(prefs);
                return new GoogleDriveSyncResult
                {
                    Ok = true,
                    Reloaded = true,
                    Message = "Drive からデータを取り込みました。",
                };
            }

            var uploaded = await UploadSyncFileAsync(
                service,
                folderId,
                localJson,
                remote,
                cancellationToken);

            UpdateSyncMarkers(prefs, localHash, uploaded.Md5Checksum, uploaded.Id!);
            prefs.LastSyncedAt = DateTimeOffset.Now;
            DriveSyncPreferencesStore.Save(prefs);
            return new GoogleDriveSyncResult { Ok = true, Message = "Drive にデータをアップロードしました。" };
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    public static async Task<(bool Ok, string Message)> InstallClientSecretsFromFileAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        try
        {
            var json = await File.ReadAllTextAsync(sourcePath, cancellationToken);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("installed", out _) &&
                !doc.RootElement.TryGetProperty("web", out _))
            {
                return (false, "Google OAuth クライアント JSON の形式が正しくありません（デスクトップ用 JSON を選んでください）。");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(ClientSecretsPath)!);
            await File.WriteAllTextAsync(ClientSecretsPath, json, cancellationToken);
            return (true, $"OAuth クライアント JSON を保存しました。\n{ClientSecretsPath}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static void UpdateSyncMarkers(
        DriveSyncPreferences prefs,
        string localHash,
        string? remoteMd5,
        string fileId)
    {
        prefs.LastSyncedLocalContentHash = localHash;
        prefs.LastSyncedRemoteMd5 = remoteMd5;
        prefs.SyncFileId = fileId;
    }

    private static string DescribeResolution(ManualShareSyncResolution resolution) =>
        resolution switch
        {
            ManualShareSyncResolution.Upload => "目安: 前回同期以降、この PC だけ内容が変わっています。",
            ManualShareSyncResolution.Download => "目安: 前回同期以降、Drive だけ内容が変わっています。",
            ManualShareSyncResolution.ConflictBothChanged => "目安: PC と Drive の両方が前回同期から変わっています。",
            ManualShareSyncResolution.AlreadyUpToDate => "目安: 前回同期した内容と同じです。",
            _ => "",
        };

    private static GoogleDriveSyncResult Fail(string message) =>
        new() { Ok = false, Message = message };

    public static async Task TryRefreshAccountEmailAsync(CancellationToken cancellationToken = default)
    {
        if (!IsClientConfigured)
        {
            return;
        }

        var prefs = DriveSyncPreferencesStore.Load();
        if (!prefs.Connected || !string.IsNullOrWhiteSpace(prefs.AccountEmail))
        {
            return;
        }

        try
        {
            var service = await CreateDriveServiceAsync(cancellationToken);
            await EnsureAccountEmailSavedAsync(service, prefs, cancellationToken);
        }
        catch
        {
            // UI 表示用のため失敗は無視
        }
    }

    private static async Task EnsureAccountEmailSavedAsync(
        DriveService service,
        DriveSyncPreferences prefs,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(prefs.AccountEmail))
        {
            return;
        }

        var email = await TryGetAccountEmailAsync(service, cancellationToken);
        if (string.IsNullOrWhiteSpace(email))
        {
            return;
        }

        prefs.AccountEmail = email;
        DriveSyncPreferencesStore.Save(prefs);
    }

    private static async Task<string?> TryGetAccountEmailAsync(
        DriveService service,
        CancellationToken cancellationToken)
    {
        try
        {
            var request = service.About.Get();
            request.Fields = "user(emailAddress)";
            var about = await request.ExecuteAsync(cancellationToken);
            return about.User?.EmailAddress;
        }
        catch
        {
            return null;
        }
    }

    private static Stream? OpenClientSecretsStream()
    {
        if (HasUserClient)
        {
            return new FileStream(ClientSecretsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        return Assembly.GetExecutingAssembly().GetManifestResourceStream(BundledClientResourceName);
    }

    private static async Task<DriveService> CreateDriveServiceAsync(CancellationToken cancellationToken)
    {
        await using var stream = OpenClientSecretsStream()
            ?? throw new InvalidOperationException(
                $"OAuth クライアント JSON がありません。\n{ClientSecretsPath}\nに配置するか、設定画面から取り込んでください。");
        var secrets = GoogleClientSecrets.FromStream(stream).Secrets;
        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            secrets,
            Scopes,
            "user",
            cancellationToken,
            new FileDataStore(TokenStorePath, true));

        return new DriveService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = ApplicationName,
        });
    }

    private static async Task<string> ResolveFolderIdAsync(
        DriveService service,
        DriveSyncPreferences prefs,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(prefs.FolderId))
        {
            try
            {
                var existing = await service.Files.Get(prefs.FolderId).ExecuteAsync(cancellationToken);
                if (existing is not null && existing.Trashed != true)
                {
                    return prefs.FolderId;
                }
            }
            catch
            {
                // fall through
            }
        }

        var escapedName = prefs.FolderName.Replace("'", "\\'", StringComparison.Ordinal);
        var query =
            $"mimeType='application/vnd.google-apps.folder' and name='{escapedName}' and trashed=false";
        var listRequest = service.Files.List();
        listRequest.Q = query;
        listRequest.Fields = "files(id,name)";
        listRequest.Spaces = "drive";
        var list = await listRequest.ExecuteAsync(cancellationToken);

        var found = list.Files?.FirstOrDefault();
        if (found?.Id is { Length: > 0 } id)
        {
            return id;
        }

        var metadata = new DriveFile
        {
            Name = prefs.FolderName,
            MimeType = "application/vnd.google-apps.folder",
        };
        var created = await service.Files.Create(metadata).ExecuteAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(created.Id))
        {
            throw new InvalidOperationException("Drive 上に同期フォルダを作成できませんでした。");
        }

        return created.Id;
    }

    private static async Task<DriveFile?> FindSyncFileAsync(
        DriveService service,
        string folderId,
        DriveSyncPreferences prefs,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(prefs.SyncFileId))
        {
            try
            {
                var byIdRequest = service.Files.Get(prefs.SyncFileId);
                byIdRequest.Fields = "id,name,modifiedTime,md5Checksum,trashed";
                var byId = await byIdRequest.ExecuteAsync(cancellationToken);
                if (byId is not null && byId.Trashed != true)
                {
                    return byId;
                }
            }
            catch
            {
                // fall through
            }
        }

        return await FindFileInFolderAsync(service, folderId, CloudSyncConstants.ManualShareSyncFileName, cancellationToken);
    }

    private static async Task<DriveFile?> FindFileInFolderAsync(
        DriveService service,
        string folderId,
        string fileName,
        CancellationToken cancellationToken)
    {
        var escapedName = fileName.Replace("'", "\\'", StringComparison.Ordinal);
        var query = $"name='{escapedName}' and '{folderId}' in parents and trashed=false";
        var listRequest = service.Files.List();
        listRequest.Q = query;
        listRequest.Fields = "files(id,name,modifiedTime,md5Checksum)";
        listRequest.Spaces = "drive";
        var list = await listRequest.ExecuteAsync(cancellationToken);
        return list.Files?.FirstOrDefault();
    }

    private static async Task<string> DownloadTextAsync(
        DriveService service,
        string fileId,
        CancellationToken cancellationToken)
    {
        await using var stream = new MemoryStream();
        await service.Files.Get(fileId).DownloadAsync(stream, cancellationToken);
        stream.Position = 0;
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private static async Task<DriveFile> UploadSyncFileAsync(
        DriveService service,
        string folderId,
        string json,
        DriveFile? existing,
        CancellationToken cancellationToken)
    {
        await using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        if (!string.IsNullOrWhiteSpace(existing?.Id))
        {
            var update = service.Files.Update(new DriveFile(), existing.Id, stream, "application/json");
            update.Fields = "id,md5Checksum";
            update.SupportsAllDrives = true;
            await update.UploadAsync(cancellationToken);
            return await service.Files.Get(existing.Id).ExecuteAsync(cancellationToken)
                ?? throw new InvalidOperationException("アップロード後のファイル情報を取得できませんでした。");
        }

        var metadata = new DriveFile
        {
            Name = CloudSyncConstants.ManualShareSyncFileName,
            Parents = [folderId],
        };
        var create = service.Files.Create(metadata, stream, "application/json");
        create.Fields = "id,md5Checksum";
        create.SupportsAllDrives = true;
        await create.UploadAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(create.ResponseBody?.Id))
        {
            throw new InvalidOperationException("Drive へのアップロードに失敗しました。");
        }

        return create.ResponseBody;
    }
}
