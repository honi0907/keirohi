using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keirohi_App.Helpers;
using Keirohi_App.Services;
using Keirohi.Avalonia.Helpers;
using Keirohi.Avalonia.Services;
using Keirohi.Avalonia.Views;

namespace Keirohi.Avalonia;

public partial class MainWindow : Window
{
    private const double PreviewPaneWidth = 520;
    private const double NavPaneWidth = 188;
    private const double PatternUnifiedEditorWidth = 672;

    private readonly InputView inputView = new();
    private readonly ExportView exportView = new();
    private readonly PatternsView patternsView = new();
    private readonly SettingsView settingsView = new();
    private bool initialized;
    private readonly DispatcherTimer lastSavedPulseTimer = new() { Interval = TimeSpan.FromMilliseconds(1100) };
    private static readonly IBrush LastSavedPulseBackground = new SolidColorBrush(Color.Parse("#4034A853"));

    public MainWindow()
    {
        InitializeComponent();
        lastSavedPulseTimer.Tick += LastSavedPulseTimer_Tick;
        Opened += MainWindow_Opened;
        AddHandler(KeyDownEvent, MainWindow_KeyDown, RoutingStrategies.Tunnel);
    }

    private void MainWindow_Opened(object? sender, EventArgs e)
    {
        if (initialized)
        {
            return;
        }

        initialized = true;
        AppHost.MainWindowInstance = this;
        AppHost.Undo.AttachExportView(exportView);
        AppHost.State.EnsureStatementDateIsToday();
        AppHost.State.DataPersisted += (_, _) =>
        {
            UpdateLastSavedLabel(pulse: true);
            CloudflareAutoSyncService.NotifyLocalDataPersisted();
        };
        UpdateLastSavedLabel();
        CloudflareAutoSyncService.RequestStartupSync();
        NavList.SelectedIndex = 0;
        UpdatePatternPane("input");
        PageHost.Content = inputView;
        RegistrationPreview.SetRegisterButton(RegisterToEntriesButton);
        exportView.PendingSelectionChanged += (_, _) => RegistrationPreview.RefreshRegisterButton();
        ConfigureSharedRegistration("input");
        _ = ReleaseNotesUiHelper.PromptOnStartupAsync();
        _ = OnlineUpdateUiHelper.PromptOnStartupAsync();
    }

    private void UpdateLastSavedLabel(bool pulse = false)
    {
        LastSavedText.Text = DataPersistenceStatusHelper.FormatLastSavedLabel(AppHost.State.DataLastWrittenAt);
        ToolTip.SetTip(LastSavedText, DataPersistenceStatusHelper.DataFolderToolTip);
        if (pulse)
        {
            PulseLastSavedBadge();
        }
    }

    private void PulseLastSavedBadge()
    {
        lastSavedPulseTimer.Stop();
        LastSavedBadge.Background = LastSavedPulseBackground;
        LastSavedText.Opacity = 1;
        lastSavedPulseTimer.Start();
    }

    private void LastSavedPulseTimer_Tick(object? sender, EventArgs e)
    {
        lastSavedPulseTimer.Stop();
        LastSavedBadge.Background = Brushes.Transparent;
        LastSavedText.Opacity = 0.65;
    }

    private void ConfigureSharedRegistration(string? navTag)
    {
        RegistrationPreview.ConfigureRegistration(
            navTag,
            navTag switch
            {
                "input" => RegisterFromInputAsync,
                "patterns" => RegisterFromPatternAsync,
                "export" => RegisterFromImportAsync,
                _ => null,
            },
            navTag == "export" ? exportView.HasCheckedPendingRows : null);
    }

    private async Task RegisterFromInputAsync()
    {
        if (PageHost.Content is not InputView inputPage)
        {
            return;
        }

        var message = await inputPage.TryRegisterEntryAsync();
        if (message is not null)
        {
            RegistrationPreview.ShowRegisterMessage(message);
        }
    }

    private async Task RegisterFromPatternAsync()
    {
        var message = await RegistrationPreview.TryApplyPatternToEntriesAsync();
        if (message is not null)
        {
            RegistrationPreview.ShowRegisterMessage(message);
        }
    }

    private async Task RegisterFromImportAsync()
    {
        var message = await exportView.TryRegisterSelectedAsync();
        if (message is not null)
        {
            RegistrationPreview.ShowRegisterMessage(message);
        }
    }

    private void NavList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is not ListBoxItem item || item.Tag is not string tag)
        {
            return;
        }

        UpdatePatternPane(tag);
        ConfigureSharedRegistration(tag);
        PageHost.Content = tag switch
        {
            "input" => inputView,
            "export" => exportView,
            "patterns" => patternsView,
            "settings" => settingsView,
            _ => inputView,
        };

        if (tag == "input")
        {
            inputView.OnNavigatedTo();
        }
        else if (tag == "export")
        {
            exportView.OnNavigatedTo();
        }
        else if (tag == "settings")
        {
            settingsView.OnNavigatedTo();
        }
    }

    private void UpdatePatternPane(string? tag)
    {
        RegistrationActionRow.IsVisible = tag != "settings";
        var show = tag == "patterns";
        PatternPaneSeparator.IsVisible = show;
        PatternListPane.IsVisible = show;
        PageHost.IsVisible = !show;
        PatternEditorHost.IsVisible = show;
        SavePatternButton.IsVisible = show;

        var showEditorColumnTitle = tag is "input" or "patterns" or "export";
        EditorColumnTitle.IsVisible = showEditorColumnTitle;
        EditorColumnTitle.Text = tag switch
        {
            "input" => "区間を入力",
            "patterns" => "編集",
            "export" => "取り込み",
            _ => EditorColumnTitle.Text ?? "",
        };
    }

    private async void SavePatternButton_Click(object? sender, RoutedEventArgs e) =>
        await PatternEditorHost.SavePatternsAsync();

    private async void RegisterToEntriesButton_Click(object? sender, RoutedEventArgs e) =>
        await RegistrationPreview.PerformRegisterAsync();

    private async void CsvSaveButton_Click(object? sender, RoutedEventArgs e) =>
        await SaveCsvAsync();

    private async void PdfSaveButton_Click(object? sender, RoutedEventArgs e) =>
        await RegistrationPreview.OpenPdfPreviewAsync();

    private async Task SaveCsvAsync()
    {
        var entries = DateFormatHelper.EntriesForSuicaSheet(AppHost.State.Entries);
        if (entries.Count == 0)
        {
            await DialogService.ShowOkAsync("出力", "出力する区間がありません。");
            return;
        }

        if (StorageProvider is not { } storage)
        {
            return;
        }

        var period = DateFormatHelper.FormatPeriodLabel(entries);
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "保存先",
            SuggestedFileName = $"バス・電車精算_申請データ_{period}.csv",
            FileTypeChoices =
            [
                new FilePickerFileType("CSV")
                {
                    Patterns = ["*.csv"],
                },
            ],
        });

        var path = file?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        await RakurakuCsvExporter.SaveAsync(entries, path);
        await DialogService.ShowOkAsync("保存しました", path);
    }

    public void NavigateToNavTag(string tag)
    {
        foreach (var item in NavList.Items.OfType<ListBoxItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.Ordinal))
            {
                NavList.SelectedItem = item;
                return;
            }
        }
    }

    private void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            return;
        }

        var undo = e.Key == Key.Z && !e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var redo = e.Key == Key.Y;
        if (!undo && !redo)
        {
            return;
        }

        if (IsTextInputFocused())
        {
            return;
        }

        if (undo)
        {
            AppHost.Undo.TryUndo();
        }
        else
        {
            AppHost.Undo.TryRedo();
        }

        e.Handled = true;
    }

    private bool IsTextInputFocused()
    {
        for (var visual = FocusManager?.GetFocusedElement() as Visual;
             visual is not null;
             visual = visual.GetVisualParent())
        {
            if (visual is TextBox)
            {
                return true;
            }
        }

        return false;
    }

    private static double ContentWidth => NavPaneWidth + PatternUnifiedEditorWidth + PreviewPaneWidth;
}
