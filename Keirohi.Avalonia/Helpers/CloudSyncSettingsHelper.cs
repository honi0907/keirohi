using Avalonia.Controls;
using Keirohi_App.Services;
using Keirohi.Avalonia.Services;

namespace Keirohi.Avalonia.Helpers;

internal static class CloudSyncSettingsHelper
{
    public static bool IsDriveClientConfigured => GoogleDriveSyncService.IsClientConfigured;

    public static bool IsUsingBundledDriveClient => GoogleDriveSyncService.IsUsingBundledClient;

    public static string ClientSecretsHintPath => GoogleDriveSyncService.ClientSecretsPath;

    public static string FormatSyncTime(DateTimeOffset? at) =>
        at is null
            ? "未同期"
            : at.Value.LocalDateTime.ToString("yyyy/MM/dd HH:mm");

    public static string FormatBackupTime(DateTimeOffset? at) =>
        at is null
            ? "—"
            : at.Value.LocalDateTime.ToString("yyyy/MM/dd HH:mm:ss");

    public static DriveSyncPreferences LoadDrivePreferences() =>
        DriveSyncPreferencesStore.Load();

    public static Task TryRefreshDriveAccountEmailAsync() =>
        GoogleDriveSyncService.TryRefreshAccountEmailAsync();

    public static void SaveDriveFolderName(string folderName) =>
        GoogleDriveSyncService.SaveFolderName(folderName);

    public static async Task<string> RunDriveSyncNowAsync(Window? owner)
    {
        var preview = await GoogleDriveSyncService.InspectAsync();
        if (!preview.Ok)
        {
            return preview.Message;
        }

        var choice = await DialogService.ShowThreeButtonAsync(
            "Drive 同期",
            BuildDriveChoiceMessage(preview),
            "Drive に送る",
            "Drive から受け取る",
            "キャンセル",
            owner,
            520);
        if (choice is not ("primary" or "secondary"))
        {
            return "同期をキャンセルしました。";
        }

        var resolution = choice == "primary"
            ? CloudSyncConflictChoice.PushLocal
            : CloudSyncConflictChoice.TakeRemote;
        var result = await GoogleDriveSyncService.SyncAsync(resolution, forceDirection: true);

        if (result.Reloaded)
        {
            AppHost.State.ReloadAfterExternalRestore();
            AppThemeHelper.Apply(AppHost.State.Settings);
        }

        return result.Message;
    }

    private static string BuildDriveChoiceMessage(GoogleDriveSyncPreview preview)
    {
        var driveTime = preview.RemoteExists
            ? FormatSyncTime(preview.DriveModifiedAt)
            : "同期ファイルなし";
        var localTime = FormatSyncTime(preview.LocalDataWrittenAt);
        var lastSync = FormatSyncTime(preview.LastSyncedAt);
        return
            $"Drive の更新日時: {driveTime}\n" +
            $"この PC の更新日時: {localTime}\n" +
            $"前回の同期: {lastSync}\n\n" +
            $"{preview.Hint}\n\n" +
            "「Drive に送る」はこの PC の内容で Drive を上書きします。\n" +
            "「Drive から受け取る」は Drive の内容でこの PC を上書きします。";
    }

    public static async Task<string> RunCloudflareSyncNowAsync(Window? owner)
    {
        var preview = await CloudflareSyncService.InspectAsync();
        if (!preview.Ok)
        {
            return preview.Message;
        }

        var choice = await DialogService.ShowThreeButtonAsync(
            "同期",
            BuildCloudflareChoiceMessage(preview),
            "クラウドに送る",
            "クラウドから受け取る",
            "キャンセル",
            owner,
            520);
        if (choice is not ("primary" or "secondary"))
        {
            return "同期をキャンセルしました。";
        }

        var resolution = choice == "primary"
            ? CloudSyncConflictChoice.PushLocal
            : CloudSyncConflictChoice.TakeRemote;
        var result = await CloudflareSyncService.SyncAsync(resolution);
        if (result.Reloaded)
        {
            AppHost.State.ReloadAfterExternalRestore();
            AppThemeHelper.Apply(AppHost.State.Settings);
        }

        return result.Message;
    }

    private static string BuildCloudflareChoiceMessage(GoogleDriveSyncPreview preview)
    {
        var remoteTime = preview.RemoteExists
            ? FormatSyncTime(preview.DriveModifiedAt)
            : "同期ファイルなし";
        var localTime = FormatSyncTime(preview.LocalDataWrittenAt);
        var lastSync = FormatSyncTime(preview.LastSyncedAt);
        return
            $"クラウドの更新日時: {remoteTime}\n" +
            $"この PC の更新日時: {localTime}\n" +
            $"前回の同期: {lastSync}\n\n" +
            $"{preview.Hint}\n\n" +
            "「クラウドに送る」はこの PC の内容でクラウドを上書きします。\n" +
            "「クラウドから受け取る」はクラウドの内容でこの PC を上書きします。";
    }

    public static Task<(bool Ok, string Message)> TryDriveSignInAsync() =>
        GoogleDriveSyncService.SignInAsync();

    public static Task DriveSignOutAsync() =>
        GoogleDriveSyncService.SignOutAsync();

    public static Task<(bool Ok, string Message)> TryRestoreLocalAsync()
    {
        if (!LocalDataSyncBackupService.HasPreSyncBackup)
        {
            return Task.FromResult((false, "復元できる同期前バックアップがありません。先に「今すぐ同期」を実行してください。"));
        }

        try
        {
            LocalDataSyncBackupService.RestorePreSyncBackup();
            AppHost.State.ReloadAfterExternalRestore();
            AppThemeHelper.Apply(AppHost.State.Settings);
            return Task.FromResult((true, "同期前のローカルデータに戻しました。"));
        }
        catch (Exception ex)
        {
            return Task.FromResult((false, ex.Message));
        }
    }
}
