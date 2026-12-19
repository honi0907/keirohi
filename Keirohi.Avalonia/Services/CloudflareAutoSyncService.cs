using Avalonia.Controls;
using Avalonia.Threading;
using Keirohi_App.Services;
using Keirohi.Avalonia.Helpers;

namespace Keirohi.Avalonia.Services;

internal static class CloudflareAutoSyncService
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromSeconds(2);
    private static readonly object Gate = new();
    private static CancellationTokenSource? debounceCts;
    private static bool running;
    private static bool pending;
    private static int suppressCount;

    public static event EventHandler<string>? StatusChanged;

    public static string LastStatus { get; private set; } = "";

    public static bool IsLoggedIn =>
        !string.IsNullOrWhiteSpace(CloudflareSyncService.Load().Token);

    public static void NotifyLocalDataPersisted()
    {
        if (!IsLoggedIn)
        {
            return;
        }

        lock (Gate)
        {
            if (suppressCount > 0 || running)
            {
                pending = true;
                return;
            }
        }

        Schedule();
    }

    public static void RequestStartupSync()
    {
        if (!IsLoggedIn)
        {
            return;
        }

        _ = RunSafeAsync(AppHost.MainWindowInstance, quiet: true);
    }

    public static Task<string> RunInteractiveAsync(Window? owner) =>
        RunSafeAsync(owner, quiet: false);

    public static IDisposable Suppress()
    {
        lock (Gate)
        {
            suppressCount++;
        }

        return new SuppressScope();
    }

    private static void Schedule()
    {
        CancellationToken token;
        lock (Gate)
        {
            debounceCts?.Cancel();
            debounceCts = new CancellationTokenSource();
            token = debounceCts.Token;
        }

        _ = DebounceAsync(token);
    }

    private static async Task DebounceAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(DebounceDelay, token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        await RunSafeAsync(AppHost.MainWindowInstance, quiet: true);
    }

    private static async Task<string> RunSafeAsync(Window? owner, bool quiet)
    {
        if (!IsLoggedIn)
        {
            return quiet ? "" : "先に Cloudflare でログインしてください。";
        }

        lock (Gate)
        {
            if (running)
            {
                pending = true;
                return quiet ? LastStatus : "同期しています…";
            }

            running = true;
        }

        try
        {
            return await RunCoreAsync(owner, quiet);
        }
        finally
        {
            var rerun = false;
            lock (Gate)
            {
                running = false;
                if (pending)
                {
                    pending = false;
                    rerun = true;
                }
            }

            if (rerun)
            {
                Schedule();
            }
        }
    }

    private static async Task<string> RunCoreAsync(Window? owner, bool quiet)
    {
        GoogleDriveSyncResult result;
        using (Suppress())
        {
            result = await CloudflareSyncService.SyncAsync();
            if (result.NeedsConflictChoice)
            {
                var preview = await CloudflareSyncService.InspectAsync();
                if (!preview.Ok)
                {
                    return Publish(preview.Message);
                }

                var choice = await DialogService.ShowThreeButtonAsync(
                    "同期",
                    CloudSyncSettingsHelper.BuildCloudflareChoiceMessage(preview),
                    "クラウドに送る",
                    "クラウドから受け取る",
                    "キャンセル",
                    owner ?? AppHost.MainWindowInstance,
                    520);
                if (choice is not ("primary" or "secondary"))
                {
                    return Publish("同期を保留しました。両方で内容が変わっています。");
                }

                var resolution = choice == "primary"
                    ? CloudSyncConflictChoice.PushLocal
                    : CloudSyncConflictChoice.TakeRemote;
                result = await CloudflareSyncService.SyncAsync(resolution);
            }
        }

        if (result.Reloaded)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                AppHost.State.ReloadAfterExternalRestore();
                AppHost.AfterExternalDataReload();
                AppThemeHelper.Apply(AppHost.State.Settings);
            });
        }

        if (!result.Ok)
        {
            return Publish(result.Message);
        }

        if (quiet && result.Message == "クラウドと既に同期済みです。")
        {
            return Publish(result.Message, notify: false);
        }

        return Publish(result.Message);
    }

    private static string Publish(string message, bool notify = true)
    {
        LastStatus = message;
        if (notify)
        {
            StatusChanged?.Invoke(null, message);
        }

        return message;
    }

    private sealed class SuppressScope : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            lock (Gate)
            {
                suppressCount = Math.Max(0, suppressCount - 1);
            }
        }
    }
}
