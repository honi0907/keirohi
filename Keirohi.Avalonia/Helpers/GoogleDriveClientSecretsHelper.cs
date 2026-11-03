using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Keirohi.Avalonia.Helpers;

internal static class GoogleDriveClientSecretsHelper
{
    public static async Task<(bool Success, string Message)> TryImportFromPickerAsync(Window? owner)
    {
        if (owner?.StorageProvider is not { } storage)
        {
            return (false, "ファイルを選べませんでした。");
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Google OAuth クライアント JSON",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("JSON") { Patterns = ["*.json"] },
            ],
        });

        var file = files.FirstOrDefault();
        if (file is null)
        {
            return (false, "ファイルが選ばれませんでした。");
        }

        var path = file.TryGetLocalPath();
        if (string.IsNullOrEmpty(path))
        {
            return (false, "ローカルパスを取得できませんでした。");
        }

        return await Services.GoogleDriveSyncService.InstallClientSecretsFromFileAsync(path);
    }
}
