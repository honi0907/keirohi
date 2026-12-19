using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Keirohi_App.Services;
using Keirohi.Avalonia.Helpers;
using Keirohi.Avalonia.Models;

namespace Keirohi.Avalonia.Views;

public partial class ExportView : UserControl
{
    private readonly ObservableCollection<MobileSuicaPdfImportRowItem> pendingRows = [];
    private int lastSkippedLines;
    private bool suppressSelectAllSync;

    public event EventHandler? PendingSelectionChanged;

    public ExportView()
    {
        InitializeComponent();
        PendingItems.ItemsSource = pendingRows;
        RefreshPendingUi();
    }

    public void OnNavigatedTo() => RefreshPendingUi();

    public bool HasCheckedPendingRows() => pendingRows.Any(r => r.IsChecked);

    public PendingImportState CapturePendingState() =>
        new()
        {
            Rows = pendingRows.Select(row => new PendingImportRowState
            {
                Entry = CloneEntry(row.Entry),
                Line = row.Line,
                IsChecked = row.IsChecked,
            }).ToList(),
            SkippedLines = lastSkippedLines,
            StatusText = StatusText.Text ?? "",
        };

    public void RestorePendingState(PendingImportState state)
    {
        foreach (var row in pendingRows)
        {
            row.PropertyChanged -= PendingRow_PropertyChanged;
        }

        pendingRows.Clear();
        lastSkippedLines = state.SkippedLines;
        foreach (var saved in state.Rows)
        {
            var row = new MobileSuicaPdfImportRowItem(CloneEntry(saved.Entry), saved.Line)
            {
                IsChecked = saved.IsChecked,
            };
            row.PropertyChanged += PendingRow_PropertyChanged;
            pendingRows.Add(row);
        }

        StatusText.Text = state.StatusText;
        RefreshPendingUi();
        PendingSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<string?> TryRegisterSelectedAsync()
    {
        var selected = pendingRows.Where(r => r.IsChecked).Select(r => r.Entry).ToList();
        if (selected.Count == 0)
        {
            await DialogService.ShowOkAsync("PDF 取込", "1件以上チェックしてください。");
            return null;
        }

        var owner = TopLevel.GetTopLevel(this) as Window ?? AppHost.MainWindowInstance;
        if (owner is null)
        {
            return null;
        }

        MobileSuicaPdfImportService.ImportResult? importResult = null;
        await AppHost.Undo.RunAsync(async () =>
        {
            importResult = await MobileSuicaPdfImportService.TryImportAsync(selected, lastSkippedLines, owner);
            if (!importResult.Success)
            {
                return;
            }

            var importedIds = importResult.ImportedEntryIds.ToHashSet(StringComparer.Ordinal);
            for (var i = pendingRows.Count - 1; i >= 0; i--)
            {
                if (importedIds.Contains(pendingRows[i].Entry.Id))
                {
                    pendingRows[i].PropertyChanged -= PendingRow_PropertyChanged;
                    pendingRows.RemoveAt(i);
                }
            }

            RefreshPendingUi();
            PendingSelectionChanged?.Invoke(this, EventArgs.Empty);
        });

        if (importResult is not { Success: true })
        {
            return null;
        }

        await DestinationBatchUiHelper.ShowForImportedEntryIdsAsync(owner, importResult.ImportedEntryIds);
        return $"{importResult.ImportedEntryIds.Count}件を明細に登録しました。";
    }

    private async void ImportPdf_Click(object? sender, RoutedEventArgs e)
    {
        var path = await PickOpenPathAsync(["pdf"], "モバイル Suica PDF を選択");
        if (path is null)
        {
            return;
        }

        MobileSuicaPdfParseResult parsed;
        try
        {
            parsed = MobileSuicaPdfImporter.ParseFile(path);
        }
        catch (Exception ex)
        {
            await DialogService.ShowOkAsync("PDF 取込", $"PDF を読み込めませんでした。\n\n{ex.Message}");
            return;
        }

        if (parsed.Entries.Count == 0)
        {
            await DialogService.ShowOkAsync(
                "PDF 取込",
                $"鉄道（入/出）またはバス等として読み取れる行がありませんでした（スキップ {parsed.SkippedLines} 行）。");
            return;
        }

        AppHost.Undo.Run(() => ReplacePendingRows(parsed.Entries, parsed.SkippedLines));
    }

    private void ReplacePendingRows(IReadOnlyList<Keirohi_App.Models.TripEntry> entries, int skippedLines)
    {
        foreach (var row in pendingRows)
        {
            row.PropertyChanged -= PendingRow_PropertyChanged;
        }

        pendingRows.Clear();
        lastSkippedLines = skippedLines;
        for (var i = 0; i < entries.Count; i++)
        {
            var row = new MobileSuicaPdfImportRowItem(
                entries[i],
                MobileSuicaPdfImportPlanner.FormatPreviewLine(entries[i], i));
            row.PropertyChanged += PendingRow_PropertyChanged;
            pendingRows.Add(row);
        }

        StatusText.Text = $"PDF から {entries.Count} 件を読み取りました（スキップ {skippedLines} 行）。チェックした行を「明細に登録」で追加します。";
        RefreshPendingUi();
        PendingSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PendingRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MobileSuicaPdfImportRowItem.IsChecked))
        {
            SyncSelectAllCheck();
            PendingSelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SelectAll_Click(object? sender, RoutedEventArgs e)
    {
        if (pendingRows.Count == 0)
        {
            return;
        }

        var selectAll = pendingRows.Any(row => !row.IsChecked);
        suppressSelectAllSync = true;
        try
        {
            foreach (var row in pendingRows)
            {
                row.IsChecked = selectAll;
            }
        }
        finally
        {
            suppressSelectAllSync = false;
        }

        SyncSelectAllCheck();
        PendingSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshPendingUi()
    {
        var hasRows = pendingRows.Count > 0;
        PendingHintText.IsVisible = !hasRows;
        SelectAllCheck.IsVisible = hasRows;
        PendingItems.IsVisible = hasRows;
        SyncSelectAllCheck();
        if (!hasRows && string.IsNullOrWhiteSpace(StatusText.Text))
        {
            StatusText.Text = "";
        }
    }

    private void SyncSelectAllCheck()
    {
        if (suppressSelectAllSync)
        {
            return;
        }

        suppressSelectAllSync = true;
        try
        {
            if (pendingRows.Count == 0)
            {
                SelectAllCheck.IsChecked = false;
                return;
            }

            var checkedCount = pendingRows.Count(row => row.IsChecked);
            SelectAllCheck.IsChecked = checkedCount == 0
                ? false
                : checkedCount == pendingRows.Count
                    ? true
                    : null;
        }
        finally
        {
            suppressSelectAllSync = false;
        }
    }

    private async Task<string?> PickOpenPathAsync(IReadOnlyList<string> extensions, string title)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is not { } storage)
        {
            return null;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("PDF") { Patterns = extensions.Select(e => $"*.{e}").ToList() },
            ],
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private static Keirohi_App.Models.TripEntry CloneEntry(Keirohi_App.Models.TripEntry source) =>
        new()
        {
            Id = source.Id,
            Date = source.Date,
            Destination = source.Destination,
            Departure = source.Departure,
            Arrival = source.Arrival,
            Note = source.Note,
            Amount = source.Amount,
            Mode = source.Mode,
            FromMobileSuicaPdf = source.FromMobileSuicaPdf,
            PdfImportOrder = source.PdfImportOrder,
        };
}
