using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Keirohi_App.Models;
using Keirohi_App.Services;
using Keirohi.Avalonia.Helpers;
using Keirohi.Avalonia.Models;

namespace Keirohi.Avalonia.Controls;

public partial class RoutePatternListPane : UserControl
{
    private readonly RoutePatternDraftService draft = AppHost.RoutePatternDraft;
    private readonly ObservableCollection<RoutePatternListRow> rows = [];
    private FareIndexService? fareIndex;
    private bool suppressSelectionSync;
    private readonly ListBoxDragReorderController<RoutePatternListRow> patternReorder;

    public RoutePatternListPane()
    {
        InitializeComponent();
        PatternList.ItemsSource = rows;
        patternReorder = new ListBoxDragReorderController<RoutePatternListRow>(
            PatternList,
            rows,
            row => row.Pattern.Id,
            ApplyPatternOrder,
            TrySyncPatternDraftOrder);
        BuildColorMenu();
        draft.StructureChanged += (_, _) => RebuildRows();
        draft.Changed += (_, _) => RefreshRowLabels();
        draft.EditorWorkingChanged += (_, _) => RefreshRowLabels();
        draft.EditorWorkingLegsChanged += (_, _) => RefreshRowLabels();
        Loaded += (_, _) =>
        {
            draft.EnsureLoaded();
            RebuildRows();
        };
    }

    private void BuildColorMenu()
    {
        ColorContextMenu.Items.Clear();
        foreach (var preset in RoutePatternListColorHelper.Presets)
        {
            var captured = preset;
            var item = new MenuItem
            {
                Header = captured.Label,
                Icon = CreateColorSwatch(captured.Hex),
            };
            item.Click += (_, _) =>
            {
                AppHost.Undo.Run(() =>
                {
                    foreach (var row in GetSelectedPatternRows())
                    {
                        draft.SetPatternListColor(row.Pattern, captured.Hex);
                        row.Refresh();
                    }
                });
            };
            ColorContextMenu.Items.Add(item);
        }
    }

    private static Border CreateColorSwatch(string? hex)
    {
        var swatch = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (hex is null)
        {
            swatch.Background = Brushes.Transparent;
            swatch.BorderBrush = new SolidColorBrush(Color.Parse("#FF8C8C8C"));
            return swatch;
        }

        swatch.Background = RoutePatternListColorHelper.ToRowBackgroundBrush(hex);
        swatch.BorderBrush = RoutePatternListColorHelper.ToAccentBarBrush(hex);
        return swatch;
    }

    private void RebuildRows()
    {
        RefreshFareIndex();
        rows.Clear();
        foreach (var pattern in draft.Draft)
        {
            var row = new RoutePatternListRow(pattern);
            row.Refresh(fareIndex, AmountSourceFor(row.Pattern));
            rows.Add(row);
        }

        PatternCountText.Text = draft.GetCountLabel();
        SyncListSelectionToDraftPrimary();
    }

    private void RefreshRowLabels()
    {
        RefreshFareIndex();
        PatternCountText.Text = draft.GetCountLabel();
        foreach (var row in rows)
        {
            row.Refresh(fareIndex, AmountSourceFor(row.Pattern));
        }
    }

    private RoutePattern AmountSourceFor(RoutePattern pattern) =>
        ReferenceEquals(pattern, draft.Selected) && draft.EditorWorking is not null
            ? draft.EditorWorking
            : pattern;

    private void RefreshFareIndex() => fareIndex = AppHost.State.GetFareIndex();

    /// <summary>一覧を再構築したあと、編集対象（draft.Selected）1 件だけに合わせる。</summary>
    private void SyncListSelectionToDraftPrimary()
    {
        var selected = draft.Selected;
        suppressSelectionSync = true;
        if (PatternList.SelectedItems is { } selectedItems)
        {
            selectedItems.Clear();
            var row = selected is null ? null : rows.FirstOrDefault(r => ReferenceEquals(r.Pattern, selected));
            if (row is not null)
            {
                selectedItems.Add(row);
            }
        }

        suppressSelectionSync = false;
        UpdateRowSelectionStates();
    }

    private void UpdateRowSelectionStates()
    {
        var selectedPatterns = GetSelectedPatternRows().Select(r => r.Pattern).ToHashSet();
        foreach (var row in rows)
        {
            row.IsSelected = selectedPatterns.Contains(row.Pattern);
        }
    }

    private IReadOnlyList<RoutePatternListRow> GetSelectedPatternRows() =>
        PatternList.SelectedItems?.OfType<RoutePatternListRow>().ToList() ?? [];

    private void PatternList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (suppressSelectionSync)
        {
            return;
        }

        var selectedRows = GetSelectedPatternRows();
        UpdateRowSelectionStates();

        if (selectedRows.Count == 0)
        {
            return;
        }

        RoutePatternListRow primary;
        if (e.AddedItems.OfType<RoutePatternListRow>().LastOrDefault() is { } added)
        {
            primary = added;
        }
        else if (draft.Selected is not null
                 && selectedRows.Any(r => ReferenceEquals(r.Pattern, draft.Selected)))
        {
            primary = selectedRows.First(r => ReferenceEquals(r.Pattern, draft.Selected));
        }
        else
        {
            primary = selectedRows[^1];
        }

        if (!ReferenceEquals(draft.Selected, primary.Pattern))
        {
            draft.Select(primary.Pattern);
        }
    }

    private void PatternList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (PatternList.SelectedItem is RoutePatternListRow row &&
            ReferenceEquals(draft.Selected, row.Pattern))
        {
            draft.RequestEditorReloadFromDraft();
        }
    }

    private void NewPattern_Click(object? sender, RoutedEventArgs e) =>
        AppHost.Undo.Run(() => draft.AddNewPattern());

    private async void DeletePattern_Click(object? sender, RoutedEventArgs e)
    {
        var selectedRows = GetSelectedPatternRows();
        if (selectedRows.Count == 0)
        {
            return;
        }

        var message = selectedRows.Count == 1
            ? "選択中のパターンを削除しますか？"
            : $"選択中の {selectedRows.Count} 件のパターンを削除しますか？";
        var confirm = await DialogService.ShowConfirmAsync(
            "パターン削除",
            message,
            "削除",
            "キャンセル");
        if (confirm)
        {
            AppHost.Undo.Run(() => draft.DeletePatterns(selectedRows.Select(r => r.Pattern).ToList()));
        }
    }

    private bool TrySyncPatternDraftOrder()
    {
        if (DraftMatchesRows())
        {
            return false;
        }

        AppHost.Undo.Run(() => draft.SyncDraftOrder(rows.Select(r => r.Pattern).ToList()));
        return true;
    }

    private void ApplyPatternOrder(IReadOnlyList<RoutePatternListRow> orderedRows)
    {
        for (var targetIndex = 0; targetIndex < orderedRows.Count; targetIndex++)
        {
            var row = orderedRows[targetIndex];
            var currentIndex = rows.IndexOf(row);
            if (currentIndex >= 0 && currentIndex != targetIndex)
            {
                rows.Move(currentIndex, targetIndex);
            }
        }

        AppHost.Undo.Run(() => draft.SyncDraftOrder(orderedRows.Select(r => r.Pattern).ToList()));
    }

    private bool DraftMatchesRows()
    {
        var savedOrder = draft.Draft;
        if (savedOrder.Count != rows.Count)
        {
            return false;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (!ReferenceEquals(rows[i].Pattern, savedOrder[i]))
            {
                return false;
            }
        }

        return true;
    }
}
