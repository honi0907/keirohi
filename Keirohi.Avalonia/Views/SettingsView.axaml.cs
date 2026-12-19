using Avalonia.Controls;
using Avalonia.Interactivity;
using Keirohi_App.Models;
using Keirohi_App.Services;
using Keirohi_App.Updates;
using Keirohi.Avalonia.Helpers;
using Keirohi.Avalonia.Services;
using Keirohi.Avalonia.Windows;

namespace Keirohi.Avalonia.Views;

public partial class SettingsView : UserControl
{
    private static readonly string[] ThemePreferences = ["System", "Light", "Dark"];
    private bool suppressSettingsSave;

    public SettingsView()
    {
        InitializeComponent();
        CardLabelBox.LostFocus += (_, _) => TryAutoSaveSettings();
        DriveFolderNameBox.LostFocus += (_, _) => SaveDriveFolderName();
        StatementDatePicker.SelectedDateChanged += (_, _) => TryAutoSaveSettings();
        AutoFillFareToggle.IsCheckedChanged += (_, _) => TryAutoSaveSettings();
        ShowSuicaPreviewPngAndPrintToggle.IsCheckedChanged += (_, _) => TryAutoSaveSettings();
        CloudflareAutoSyncService.StatusChanged += (_, message) =>
        {
            UpdateStatusText.Text = message;
            RefreshSyncPanels();
        };
    }

    public void OnNavigatedTo()
    {
        suppressSettingsSave = true;
        AppHost.State.EnsureStatementDateIsToday();
        var s = AppHost.State.Settings;
        CardLabelBox.Text = s.SuicaCardLabel;
        IsoDateHelper.SetFromIso(StatementDatePicker, s.StatementDate);
        SelectThemePreference(s.ThemePreference);
        AutoFillFareToggle.IsChecked = s.AutoFillFareEnabled;
        ShowSuicaPreviewPngAndPrintToggle.IsChecked = s.ShowSuicaPreviewPngAndPrint;
        suppressSettingsSave = false;
        RefreshMobileWebQrImage();
        VersionText.Text = $"現在のバージョン: {AppVersionReader.GetCurrentVersion()}";
        RefreshJsonImportBackupUi();
        RefreshSyncPanels();
        RefreshDriveSyncUi();
        _ = RefreshDriveAccountEmailIfNeededAsync();
        _ = RefreshCloudflareUsersAsync();
    }

    private bool suppressProviderChange;

    private void RefreshSyncPanels()
    {
        var prefs = CloudflareSyncService.Load();
        var google = string.Equals(prefs.Provider, "google", StringComparison.OrdinalIgnoreCase);
        if (SyncProviderBox.Items.Count == 0)
        {
            SyncProviderBox.Items.Add("Cloudflare");
            SyncProviderBox.Items.Add("Google Drive");
        }

        suppressProviderChange = true;
        SyncProviderBox.SelectedIndex = google ? 1 : 0;
        suppressProviderChange = false;
        CloudflareSyncPanel.IsVisible = true;
        GoogleDriveSyncPanel.IsVisible = false;

        CloudflareApiUrlBox.Text = prefs.ApiBaseUrl;
        CloudflareEmailBox.Text = prefs.Email ?? "";
        var loggedIn = !string.IsNullOrWhiteSpace(prefs.Token);
        var syncTime = CloudSyncSettingsHelper.FormatSyncTime(prefs.LastSyncedAt);
        var autoStatus = string.IsNullOrWhiteSpace(CloudflareAutoSyncService.LastStatus)
            ? ""
            : $" · {CloudflareAutoSyncService.LastStatus}";
        CloudflareStatusText.Text = loggedIn
            ? $"ログイン: {prefs.Email}（{prefs.Role}） · 前回同期: {syncTime}{autoStatus}"
            : $"未ログイン · 前回同期: {syncTime}";
        CloudflareLoginFields.IsVisible = !loggedIn;
        CloudflareAuthButton.Content = loggedIn ? "ログアウト" : "ログイン";
        CloudflareSetupPanel.IsVisible = false;
        CloudflareAdminPanel.IsVisible = false;
    }

    private void SyncProviderBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (suppressProviderChange || SyncProviderBox.SelectedIndex < 0)
        {
            return;
        }

        CloudflareSyncService.SaveProvider(SyncProviderBox.SelectedIndex == 1 ? "google" : "cloudflare");
        RefreshSyncPanels();
    }

    private void SaveCloudflareApiUrl()
    {
        var url = CloudflareApiUrlBox.Text;
        if (!string.IsNullOrWhiteSpace(url))
        {
            CloudflareSyncService.SaveApiBaseUrl(url);
        }
    }

    private bool RememberLoginChecked => CloudflareRememberBox.IsChecked == true;

    private void CloudflarePasswordReveal_Click(object? sender, RoutedEventArgs e) =>
        TogglePasswordReveal(
            CloudflarePasswordBox,
            CloudflarePasswordRevealIcon,
            CloudflarePasswordRevealOffIcon,
            sender as Button);

    private void CloudflarePasswordConfirmReveal_Click(object? sender, RoutedEventArgs e) =>
        TogglePasswordReveal(
            CloudflarePasswordConfirmBox,
            CloudflarePasswordConfirmRevealIcon,
            CloudflarePasswordConfirmRevealOffIcon,
            sender as Button);

    private static void TogglePasswordReveal(TextBox box, Control eye, Control eyeOff, Button? button)
    {
        var reveal = box.PasswordChar != '\0';
        box.PasswordChar = reveal ? '\0' : '*';
        eye.IsVisible = !reveal;
        eyeOff.IsVisible = reveal;
        if (button != null)
        {
            ToolTip.SetTip(button, reveal ? "パスワードを隠す" : "パスワードを表示");
        }
    }

    private async void CloudflareSetup_Click(object? sender, RoutedEventArgs e)
    {
        SaveCloudflareApiUrl();
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        var (ok, message) = await CloudflareSyncService.SetupAdminAsync(
            CloudflareEmailBox.Text ?? "",
            CloudflarePasswordBox.Text ?? "",
            CloudflareSetupTokenBox.Text ?? "");
        UpdateStatusText.Text = message;
        if (!ok)
        {
            await DialogService.ShowOkAsync("管理者の作成", message, owner);
        }
    }

    private async void CloudflareSignup_Click(object? sender, RoutedEventArgs e)
    {
        SaveCloudflareApiUrl();
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        var password = CloudflarePasswordBox.Text ?? "";
        if (password != (CloudflarePasswordConfirmBox.Text ?? ""))
        {
            await DialogService.ShowOkAsync("新規登録", "パスワード（確認）が一致しません。", owner);
            return;
        }

        var (ok, message) = await CloudflareSyncService.SignupAsync(
            CloudflareEmailBox.Text ?? "",
            password,
            RememberLoginChecked);
        UpdateStatusText.Text = message;
        RefreshSyncPanels();
        await RefreshCloudflareUsersAsync();
        if (!ok)
        {
            await DialogService.ShowOkAsync("新規登録", message, owner);
            return;
        }

        CloudflareAutoSyncService.RequestStartupSync();
    }

    private async void CloudflareAuth_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        if (!string.IsNullOrWhiteSpace(CloudflareSyncService.Load().Token))
        {
            await CloudflareSyncService.LogoutAsync();
            UpdateStatusText.Text = "ログアウトしました。";
            RefreshSyncPanels();
            return;
        }

        SaveCloudflareApiUrl();
        var (ok, message) = await CloudflareSyncService.LoginAsync(
            CloudflareEmailBox.Text ?? "",
            CloudflarePasswordBox.Text ?? "",
            RememberLoginChecked);
        UpdateStatusText.Text = message;
        RefreshSyncPanels();
        await RefreshCloudflareUsersAsync();
        if (!ok)
        {
            await DialogService.ShowOkAsync("ログイン", message, owner);
            return;
        }

        CloudflareAutoSyncService.RequestStartupSync();
    }

    private async void CloudflareSyncNow_Click(object? sender, RoutedEventArgs e)
    {
        SaveCloudflareApiUrl();
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        UpdateStatusText.Text = "クラウドと同期しています…";
        var message = await CloudSyncSettingsHelper.RunCloudflareSyncNowAsync(owner);
        UpdateStatusText.Text = message;
        RefreshSyncPanels();
        RefreshJsonImportBackupUi();
    }

    private async void CloudflareAddUser_Click(object? sender, RoutedEventArgs e)
    {
        var (ok, message) = await CloudflareSyncService.CreateUserAsync(
            CloudflareNewUserEmailBox.Text ?? "",
            CloudflareNewUserPasswordBox.Text ?? "");
        UpdateStatusText.Text = message;
        if (ok)
        {
            CloudflareNewUserEmailBox.Text = "";
            CloudflareNewUserPasswordBox.Text = "";
        }

        await RefreshCloudflareUsersAsync();
    }

    private async void CloudflareDisableUser_Click(object? sender, RoutedEventArgs e)
    {
        var (ok, message) = await CloudflareSyncService.DisableUserAsync(CloudflareManageUserIdBox.Text ?? "");
        UpdateStatusText.Text = message;
        if (ok)
        {
            await RefreshCloudflareUsersAsync();
        }
    }

    private async void CloudflareResetPassword_Click(object? sender, RoutedEventArgs e)
    {
        var (ok, message) = await CloudflareSyncService.ResetPasswordAsync(
            CloudflareManageUserIdBox.Text ?? "",
            CloudflareNewUserPasswordBox.Text ?? "");
        UpdateStatusText.Text = message;
    }

    private async Task RefreshCloudflareUsersAsync()
    {
        var prefs = CloudflareSyncService.Load();
        if (prefs.Role != "admin")
        {
            CloudflareUserListText.Text = "";
            return;
        }

        var users = await CloudflareSyncService.ListUsersAsync();
        CloudflareUserListText.Text = users.Count == 0
            ? "ユーザーはいません。"
            : string.Join(
                "\n",
                users.Select(user =>
                    $"{user.Email} · {user.Role}{(user.Disabled != 0 ? " · 停止" : "")}\n{user.Id}"));
    }

    private void RefreshMobileWebQrImage()
    {
        var url = AppHost.State.Settings.MobileWebUrl;
        MobileWebQrImage.Source = MobileWebQrCodeHelper.TryCreateBitmap(url);
    }

    private void TryAutoSaveSettings()
    {
        if (suppressSettingsSave)
        {
            return;
        }

        PersistSettings();
        AppThemeHelper.Apply(AppHost.State.Settings);
    }

    private void RefreshJsonImportBackupUi()
    {
        var manifest = LocalDataSyncBackupService.GetPreSyncBackupManifest();
        JsonImportBackupStatusText.Text = manifest is null
            ? "取り込み前バックアップ: なし（JSON を読み込むと自動作成）"
            : $"取り込み前バックアップ: {CloudSyncSettingsHelper.FormatBackupTime(manifest.CreatedAt)}";
        RestoreJsonImportBackupButton.IsEnabled = LocalDataSyncBackupService.HasPreSyncBackup;
    }

    private async void ManualShareExport_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        var (success, message) = await ManualDataShareHelper.TryExportAsync(owner);
        UpdateStatusText.Text = message;
        if (success)
        {
            await DialogService.ShowOkAsync("JSON をダウンロード", message, owner);
        }
    }

    private async void ManualShareImport_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        var (success, message) = await ManualDataShareHelper.TryImportAsync(owner);
        UpdateStatusText.Text = message;
        RefreshJsonImportBackupUi();
    }

    private void RefreshDriveSyncUi()
    {
        var prefs = CloudSyncSettingsHelper.LoadDrivePreferences();
        DriveFolderNameBox.Text = string.IsNullOrWhiteSpace(prefs.FolderName) ? "通勤経路費" : prefs.FolderName;
        var oauthOk = CloudSyncSettingsHelper.IsDriveClientConfigured;
        DriveImportOAuthJsonButton.IsEnabled = true;
        DriveOAuthStatusText.Text = !oauthOk
            ? $"OAuth JSON: 未設定（{CloudSyncSettingsHelper.ClientSecretsHintPath}）"
            : CloudSyncSettingsHelper.IsUsingBundledDriveClient
                ? "OAuth JSON: 同梱のクライアントを使用"
                : "OAuth JSON: 設定済み（通常は再取り込み不要）";
        DriveSyncStatusText.Text = FormatDriveSyncStatusLine(prefs);
    }

    private static string FormatDriveSyncStatusLine(DriveSyncPreferences prefs)
    {
        var syncTime = CloudSyncSettingsHelper.FormatSyncTime(prefs.LastSyncedAt);
        if (!prefs.Connected)
        {
            return $"未ログイン · 前回同期: {syncTime}";
        }

        if (!string.IsNullOrWhiteSpace(prefs.AccountEmail))
        {
            return $"ログイン: {prefs.AccountEmail} · 前回同期: {syncTime}";
        }

        return $"ログイン済み · 前回同期: {syncTime}";
    }

    private async Task RefreshDriveAccountEmailIfNeededAsync()
    {
        var prefs = CloudSyncSettingsHelper.LoadDrivePreferences();
        if (!prefs.Connected || !string.IsNullOrWhiteSpace(prefs.AccountEmail))
        {
            return;
        }

        await CloudSyncSettingsHelper.TryRefreshDriveAccountEmailAsync();
        RefreshDriveSyncUi();
    }

    private void SaveDriveFolderName()
    {
        CloudSyncSettingsHelper.SaveDriveFolderName(DriveFolderNameBox.Text ?? "");
    }

    private async void DriveImportOAuthJson_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        var (ok, message) = await GoogleDriveClientSecretsHelper.TryImportFromPickerAsync(owner);
        UpdateStatusText.Text = message;
        RefreshDriveSyncUi();
        if (ok)
        {
            await DialogService.ShowOkAsync("OAuth JSON", message, owner);
        }
    }

    private async void DriveSignIn_Click(object? sender, RoutedEventArgs e)
    {
        SaveDriveFolderName();
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        var (ok, message) = await CloudSyncSettingsHelper.TryDriveSignInAsync();
        UpdateStatusText.Text = message;
        RefreshDriveSyncUi();
        if (!ok)
        {
            await DialogService.ShowOkAsync("Google ログイン", message, owner);
        }
    }

    private async void DriveSignOut_Click(object? sender, RoutedEventArgs e)
    {
        await CloudSyncSettingsHelper.DriveSignOutAsync();
        UpdateStatusText.Text = "Google からログアウトしました。";
        RefreshDriveSyncUi();
    }

    private async void DriveSyncNow_Click(object? sender, RoutedEventArgs e)
    {
        SaveDriveFolderName();
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        UpdateStatusText.Text = "Drive と同期しています…";
        var message = await CloudSyncSettingsHelper.RunDriveSyncNowAsync(owner);
        UpdateStatusText.Text = message;
        RefreshDriveSyncUi();
        RefreshJsonImportBackupUi();
    }

    private async void RestoreJsonImportBackup_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        var ok = await DialogService.ShowConfirmAsync(
            "取り込み前のデータに戻す",
            "JSON 取り込みの直前に退避したデータに戻します。現在の明細・パターン・運賃履歴は上書きされます。よろしいですか？",
            "戻す",
            "キャンセル",
            owner);
        if (!ok)
        {
            return;
        }

        var (success, message) = await CloudSyncSettingsHelper.TryRestoreLocalAsync();
        UpdateStatusText.Text = message;
        RefreshJsonImportBackupUi();
    }

    private async void CheckUpdate_Click(object? sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "更新を確認しています...";
        try
        {
            await OnlineUpdateUiHelper.RunFromSettingsAsync(message => UpdateStatusText.Text = message);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void StatementDateToday_Click(object? sender, RoutedEventArgs e)
    {
        StatementDatePicker.SelectedDate = DateTime.Today;
        TryAutoSaveSettings();
    }

    private async void FareHistory_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        if (owner is null)
        {
            return;
        }

        await new FareMemoryWindow().ShowDialog(owner);
    }

    private void ThemeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (suppressSettingsSave || ThemeCombo.SelectedIndex < 0)
        {
            return;
        }

        TryAutoSaveSettings();
    }

    private void PersistSettings()
    {
        var current = AppHost.State.Settings;
        AppHost.State.UpdateSettings(new AppSettings
        {
            SuicaCardLabel = CardLabelBox.Text?.Trim() ?? "",
            StatementDate = IsoDateHelper.ToIsoString(StatementDatePicker.SelectedDate) is { Length: > 0 } iso
                ? iso
                : DateTime.Today.ToString("yyyy-MM-dd"),
            EkispertApiKey = current.EkispertApiKey,
            ThemePreference = ReadThemePreference(),
            AutoFillFareEnabled = AutoFillFareToggle.IsChecked == true,
            ShowSuicaPreviewPngAndPrint = ShowSuicaPreviewPngAndPrintToggle.IsChecked == true,
            PrintImageScale = current.PrintImageScale,
            PrintOffsetXmm = current.PrintOffsetXmm,
            PrintOffsetYmm = current.PrintOffsetYmm,
            PrintMarginLeft = current.PrintMarginLeft,
            PrintMarginRight = current.PrintMarginRight,
            PrintMarginTop = current.PrintMarginTop,
            PrintMarginBottom = current.PrintMarginBottom,
            PrintLayoutDefaultsV2Applied = current.PrintLayoutDefaultsV2Applied,
            ReleaseNotesAcknowledgedVersion = current.ReleaseNotesAcknowledgedVersion,
            MobileWebUrl = current.MobileWebUrl,
        });
    }

    private void OpenMobileWebUrl_Click(object? sender, RoutedEventArgs e)
    {
        if (!MobileWebUrlDefaults.TryCreateUri(AppHost.State.Settings.MobileWebUrl, out var uri))
        {
            UpdateStatusText.Text = "URL の形式が正しくありません（https:// で始まる必要があります）。";
            return;
        }

        BrowserLauncher.OpenUri(uri);
    }

    private async void ReleaseNotesHistory_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        if (owner is null)
        {
            return;
        }

        await new ReleaseNotesHistoryWindow().ShowDialog(owner);
    }

    private static string ThemeLabel(string preference) =>
        preference switch
        {
            "Light" => "ライト",
            "Dark" => "ダーク",
            _ => "システムに合わせる",
        };

    private void SelectThemePreference(string preference)
    {
        var index = Array.IndexOf(ThemePreferences, preference);
        ThemeCombo.SelectedIndex = index >= 0 ? index : 0;
    }

    private string ReadThemePreference()
    {
        var index = ThemeCombo.SelectedIndex;
        return index >= 0 && index < ThemePreferences.Length
            ? ThemePreferences[index]
            : ThemePreferences[0];
    }
}
