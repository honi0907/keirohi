using System.Text.Json;
using System.Text.Json.Serialization;
using Keirohi_App.Models;
using Keirohi.Avalonia.Models;
using Keirohi.Avalonia.Views;

namespace Keirohi.Avalonia.Services;

public sealed class UndoRedoService
{
    private const int MaxSteps = 50;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly List<EditSnapshot> undoStack = [];
    private readonly List<EditSnapshot> redoStack = [];
    private ExportView? exportView;
    private bool recording;

    public void AttachExportView(ExportView view) => exportView = view;

    public void Run(Action action)
    {
        if (recording)
        {
            action();
            return;
        }

        var before = Capture();
        recording = true;
        try
        {
            action();
        }
        finally
        {
            recording = false;
        }

        PushIfChanged(before);
    }

    public async Task RunAsync(Func<Task> action)
    {
        if (recording)
        {
            await action();
            return;
        }

        var before = Capture();
        recording = true;
        try
        {
            await action();
        }
        finally
        {
            recording = false;
        }

        PushIfChanged(before);
    }

    public async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        if (recording)
        {
            return await action();
        }

        var before = Capture();
        recording = true;
        T result;
        try
        {
            result = await action();
        }
        finally
        {
            recording = false;
        }

        PushIfChanged(before);
        return result;
    }

    public bool TryUndo()
    {
        if (undoStack.Count == 0)
        {
            return false;
        }

        var current = Capture();
        var previous = undoStack[^1];
        undoStack.RemoveAt(undoStack.Count - 1);
        redoStack.Add(current);
        Restore(previous);
        return true;
    }

    public bool TryRedo()
    {
        if (redoStack.Count == 0)
        {
            return false;
        }

        var current = Capture();
        var next = redoStack[^1];
        redoStack.RemoveAt(redoStack.Count - 1);
        undoStack.Add(current);
        Restore(next);
        return true;
    }

    public void Clear()
    {
        undoStack.Clear();
        redoStack.Clear();
    }

    private void PushIfChanged(EditSnapshot before)
    {
        var after = Capture();
        if (SnapshotsEqual(before, after))
        {
            return;
        }

        undoStack.Add(before);
        if (undoStack.Count > MaxSteps)
        {
            undoStack.RemoveAt(0);
        }

        redoStack.Clear();
    }

    private EditSnapshot Capture()
    {
        AppHost.RoutePatternDraft.EnsureLoaded();
        return new EditSnapshot
        {
            EntrySets = AppHost.State.CaptureEntrySetStore(),
            Patterns = AppHost.State.CapturePatterns(),
            PatternDraft = AppHost.RoutePatternDraft.CaptureDraftState(),
            PendingImport = exportView?.CapturePendingState() ?? new PendingImportState(),
        };
    }

    private void Restore(EditSnapshot snapshot)
    {
        AppHost.State.RestoreEntrySetsAndPatterns(snapshot.EntrySets, snapshot.Patterns);
        AppHost.RoutePatternDraft.RestoreDraftState(snapshot.PatternDraft);
        exportView?.RestorePendingState(snapshot.PendingImport);
    }

    private static bool SnapshotsEqual(EditSnapshot left, EditSnapshot right) =>
        string.Equals(Serialize(left), Serialize(right), StringComparison.Ordinal);

    private static string Serialize(EditSnapshot snapshot) =>
        JsonSerializer.Serialize(snapshot, JsonOptions);

    private sealed class EditSnapshot
    {
        public EntrySetStore EntrySets { get; set; } = new();

        public List<RoutePattern> Patterns { get; set; } = [];

        public PatternDraftState PatternDraft { get; set; } = new();

        public PendingImportState PendingImport { get; set; } = new();
    }
}
