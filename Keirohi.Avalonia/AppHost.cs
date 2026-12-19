using Keirohi_App.Services;
using Keirohi.Avalonia.Services;

namespace Keirohi.Avalonia;

public static class AppHost
{
    public static AppStateService State { get; } = new();

    public static RoutePatternDraftService RoutePatternDraft { get; } = new(() => State);

    public static UndoRedoService Undo { get; } = new();

    public static MainWindow? MainWindowInstance { get; set; }

    public static void AfterExternalDataReload()
    {
        RoutePatternDraft.ReloadFromSaved();
        Undo.Clear();
    }
}
