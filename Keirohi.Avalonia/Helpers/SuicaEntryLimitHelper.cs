using Keirohi_App.Services;

namespace Keirohi.Avalonia.Helpers;

public static class SuicaEntryLimitHelper
{
    public static int Remaining =>
        Math.Max(0, AppStateService.MaxSuicaEntries - AppHost.State.Entries.Count);

    public static bool IsAtLimit =>
        AppHost.State.Entries.Count >= AppStateService.MaxSuicaEntries;

    public static string LimitMessage =>
        $"Suica明細は{AppStateService.MaxSuicaEntries}件までです。CSV保存またはPDFで保存したあと、新しいセットで続けてください。";

    public static async Task<bool> BlockIfAtLimitWithExportOfferAsync()
    {
        if (!IsAtLimit)
        {
            return false;
        }

        await DialogService.ShowOkAsync("上限", LimitMessage);
        return true;
    }

    public static async Task OfferExportAfterFillAsync(string reason)
    {
        await DialogService.ShowOkAsync(
            $"{AppStateService.MaxSuicaEntries}件に達しました",
            reason);
    }
}
