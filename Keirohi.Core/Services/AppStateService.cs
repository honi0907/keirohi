using System.Text.Json;
using System.Text.Json.Serialization;
using Keirohi_App.Models;

namespace Keirohi_App.Services;

public sealed class AppStateService
{
    public const int MaxSuicaEntries = 54;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string dataDir;
    private readonly string legacyEntriesPath;
    private readonly string entrySetsPath;
    private readonly string settingsPath;
    private readonly string patternsPath;
    private readonly string fareMemoryPath;

    private EntrySetStore entrySetStore = new();
    private List<FareMemoryRow> fareMemoryRows = [];
    private string? lastAddedEntryIdForUiFocus;

    public AppStateService()
    {
        dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Keirohi");
        Directory.CreateDirectory(dataDir);
        legacyEntriesPath = Path.Combine(dataDir, "entries.json");
        entrySetsPath = Path.Combine(dataDir, "entry-sets.json");
        settingsPath = Path.Combine(dataDir, "settings.json");
        patternsPath = Path.Combine(dataDir, "patterns.json");
        fareMemoryPath = Path.Combine(dataDir, "fare-memory.json");
        Load();
    }

    /// <summary>現在選択中のセットの明細（従来 API）。</summary>
    public List<TripEntry> Entries => GetActiveSet().Entries;

    public string ActiveEntrySetId => entrySetStore.ActiveSetId;

    public IReadOnlyList<EntrySet> EntrySets => entrySetStore.Sets;

    public EntrySet? ActiveEntrySet =>
        entrySetStore.Sets.FirstOrDefault(s => s.Id == entrySetStore.ActiveSetId);

    /// <summary>直前の AddEntry / AddEntries で追加した行（一覧スクロール用）。UI が1回だけ取り出す。</summary>
    public string? ConsumeLastAddedEntryIdForUiFocus()
    {
        var id = lastAddedEntryIdForUiFocus;
        lastAddedEntryIdForUiFocus = null;
        return id;
    }

    public AppSettings Settings { get; private set; } = new();

    public List<RoutePattern> Patterns { get; private set; } = [];

    public DateTimeOffset? DataLastWrittenAt { get; private set; }

    public event EventHandler? Changed;

    public event EventHandler? DataPersisted;

    public void Load()
    {
        LoadEntrySets();
        Settings = LoadJson<AppSettings>(settingsPath) ?? new AppSettings();
        if (ApplyPrintLayoutDefaultsV2(Settings))
        {
            SaveJson(settingsPath, Settings);
        }

        Patterns = LoadJson<List<RoutePattern>>(patternsPath) ?? [];
        LoadFareMemory();
        RefreshDataLastWrittenFromDisk();
    }

    /// <summary>ディスク上の JSON を再読み込みし、UI へ変更を通知（同期前バックアップからの復元後など）。</summary>
    public void ReloadAfterExternalRestore()
    {
        Load();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public EntrySetStore CaptureEntrySetStore() =>
        JsonSerializer.Deserialize<EntrySetStore>(
            JsonSerializer.Serialize(entrySetStore, JsonOptions),
            JsonOptions)!;

    public List<RoutePattern> CapturePatterns() =>
        JsonSerializer.Deserialize<List<RoutePattern>>(
            JsonSerializer.Serialize(Patterns, JsonOptions),
            JsonOptions)!;

    /// <summary>明細セットとパターンだけを控えから戻す。運賃記憶と設定は触らない。</summary>
    public void RestoreEntrySetsAndPatterns(EntrySetStore store, IReadOnlyList<RoutePattern> patterns)
    {
        entrySetStore = JsonSerializer.Deserialize<EntrySetStore>(
            JsonSerializer.Serialize(store, JsonOptions),
            JsonOptions)!;
        if (entrySetStore.Sets.Count == 0)
        {
            var fallback = new EntrySet { Name = "セット 1" };
            entrySetStore.Sets.Add(fallback);
            entrySetStore.ActiveSetId = fallback.Id;
        }
        else if (entrySetStore.Sets.All(s => s.Id != entrySetStore.ActiveSetId))
        {
            entrySetStore.ActiveSetId = entrySetStore.Sets[0].Id;
        }

        Patterns = JsonSerializer.Deserialize<List<RoutePattern>>(
            JsonSerializer.Serialize(patterns, JsonOptions),
            JsonOptions)!;
        lastAddedEntryIdForUiFocus = null;
        SaveEntrySets();
        SaveJson(patternsPath, Patterns);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public FareIndexService GetFareIndex() => FareIndexService.BuildFromMemory(fareMemoryRows);

    public void RememberFare(string departure, string arrival, int amount)
    {
        if (!UpsertFareMemoryRow(departure, arrival, amount))
        {
            return;
        }

        SaveJson(fareMemoryPath, fareMemoryRows);
    }

    public IReadOnlyList<FareMemoryRow> GetFareMemory() =>
        fareMemoryRows
            .Select(row => new FareMemoryRow
            {
                Departure = row.Departure,
                Arrival = row.Arrival,
                Amount = row.Amount,
            })
            .ToList();

    public IReadOnlyList<RouteSectionHistoryEntry> GetRouteSectionHistory() =>
        RouteSectionHistoryCatalog.Build(EntrySets, GetFareMemory());

    public void ReplaceFareMemory(IReadOnlyList<FareMemoryRow> rows)
    {
        var next = new List<FareMemoryRow>();
        foreach (var row in rows)
        {
            var departure = row.Departure.Trim();
            var arrival = row.Arrival.Trim();
            if (string.IsNullOrWhiteSpace(departure) || string.IsNullOrWhiteSpace(arrival) || row.Amount <= 0)
            {
                continue;
            }

            var existing = next.FindIndex(item =>
                string.Equals(item.Departure, departure, StringComparison.Ordinal)
                && string.Equals(item.Arrival, arrival, StringComparison.Ordinal));
            if (existing >= 0)
            {
                next[existing].Amount = row.Amount;
            }
            else
            {
                next.Add(new FareMemoryRow
                {
                    Departure = departure,
                    Arrival = arrival,
                    Amount = row.Amount,
                });
            }
        }

        fareMemoryRows = next;
        SaveJson(fareMemoryPath, fareMemoryRows);
    }

    private bool UpsertFareMemoryRow(string departure, string arrival, int amount)
    {
        if (string.IsNullOrWhiteSpace(departure) || string.IsNullOrWhiteSpace(arrival) || amount <= 0)
        {
            return false;
        }

        var dep = departure.Trim();
        var arr = arrival.Trim();
        var existing = fareMemoryRows.FindIndex(r =>
            string.Equals(r.Departure, dep, StringComparison.Ordinal)
            && string.Equals(r.Arrival, arr, StringComparison.Ordinal));
        if (existing >= 0)
        {
            if (fareMemoryRows[existing].Amount == amount)
            {
                return false;
            }

            fareMemoryRows[existing].Amount = amount;
        }
        else
        {
            fareMemoryRows.Add(new FareMemoryRow
            {
                Departure = dep,
                Arrival = arr,
                Amount = amount,
            });
        }

        return true;
    }

    public void RefreshDataLastWrittenFromDisk()
    {
        DateTimeOffset? latest = null;
        foreach (var path in new[] { patternsPath, entrySetsPath, settingsPath, fareMemoryPath })
        {
            if (!File.Exists(path))
            {
                continue;
            }

            var written = new DateTimeOffset(File.GetLastWriteTime(path));
            if (latest is null || written > latest)
            {
                latest = written;
            }
        }

        DataLastWrittenAt = latest;
    }

    public void Save()
    {
        SaveEntrySets();
        SaveJson(settingsPath, Settings);
        SaveJson(patternsPath, Patterns);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SelectEntrySet(string setId)
    {
        if (setId == entrySetStore.ActiveSetId)
        {
            return;
        }

        if (entrySetStore.Sets.All(s => s.Id != setId))
        {
            return;
        }

        entrySetStore.ActiveSetId = setId;
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public EntrySet AddEntrySet(string? name = null)
    {
        var set = new EntrySet
        {
            Name = name ?? NextEntrySetName(),
        };
        entrySetStore.Sets.Add(set);
        entrySetStore.ActiveSetId = set.Id;
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
        return set;
    }

    public void RenameEntrySet(string setId, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        var set = entrySetStore.Sets.FirstOrDefault(s => s.Id == setId);
        if (set is null)
        {
            return;
        }

        set.Name = trimmed;
        set.NameManuallySet = true;
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool TryRemoveEntrySet(string setId)
    {
        if (entrySetStore.Sets.Count <= 1)
        {
            return false;
        }

        var index = entrySetStore.Sets.FindIndex(s => s.Id == setId);
        if (index < 0)
        {
            return false;
        }

        entrySetStore.Sets.RemoveAt(index);
        if (entrySetStore.ActiveSetId == setId)
        {
            entrySetStore.ActiveSetId = entrySetStore.Sets[0].Id;
        }

        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void AddEntry(TripEntry entry)
    {
        if (Entries.Count >= MaxSuicaEntries)
        {
            throw new InvalidOperationException($"Suica明細は{MaxSuicaEntries}件までです。");
        }

        Entries.Add(entry);
        lastAddedEntryIdForUiFocus = entry.Id;
        RememberFare(entry.Departure, entry.Arrival, entry.Amount);
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <returns>実際に追加した件数</returns>
    public int AddEntries(IEnumerable<TripEntry> newEntries)
    {
        var room = MaxSuicaEntries - Entries.Count;
        if (room <= 0)
        {
            return 0;
        }

        var batch = newEntries.Take(room).ToList();
        if (batch.Count == 0)
        {
            return 0;
        }

        Entries.AddRange(batch);
        lastAddedEntryIdForUiFocus = batch[^1].Id;
        foreach (var entry in batch)
        {
            RememberFare(entry.Departure, entry.Arrival, entry.Amount);
        }

        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
        return batch.Count;
    }

    public void UpdatePatterns(IEnumerable<RoutePattern> patterns)
    {
        Patterns = patterns.ToList();
        SaveJson(patternsPath, Patterns);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RemoveEntry(string id)
    {
        Entries.RemoveAll(e => e.Id == id);
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateEntry(TripEntry updated)
    {
        var index = Entries.FindIndex(e => e.Id == updated.Id);
        if (index < 0)
        {
            return;
        }

        Entries[index] = updated;
        RememberFare(updated.Departure, updated.Arrival, updated.Amount);
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>目的地だけ一括更新（PDF 取込後のまとめ入力。運賃記憶は更新しない）。</summary>
    public int UpdateEntryDestinations(IReadOnlyDictionary<string, string> idToDestination)
    {
        if (idToDestination.Count == 0)
        {
            return 0;
        }

        var updated = 0;
        foreach (var entry in Entries)
        {
            if (!idToDestination.TryGetValue(entry.Id, out var raw))
            {
                continue;
            }

            var dest = raw.Trim();
            if (dest.Length == 0 || string.Equals(entry.Destination, dest, StringComparison.Ordinal))
            {
                continue;
            }

            entry.Destination = dest;
            updated++;
        }

        if (updated == 0)
        {
            return 0;
        }

        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    private void LoadFareMemory()
    {
        fareMemoryRows = LoadJson<List<FareMemoryRow>>(fareMemoryPath) ?? [];
        if (fareMemoryRows.Count > 0)
        {
            return;
        }

        var changed = false;
        foreach (var set in entrySetStore.Sets)
        {
            foreach (var entry in set.Entries)
            {
                changed |= UpsertFareMemoryRow(entry.Departure, entry.Arrival, entry.Amount);
            }
        }

        if (changed)
        {
            SaveJson(fareMemoryPath, fareMemoryRows);
        }
    }

    /// <summary>同一日付内の Suica 行順（↑↓）用。</summary>
    public void MoveEntry(string id, int delta)
    {
        var index = Entries.FindIndex(e => e.Id == id);
        if (index < 0)
        {
            return;
        }

        var target = index + delta;
        if (target < 0 || target >= Entries.Count)
        {
            return;
        }

        (Entries[index], Entries[target]) = (Entries[target], Entries[index]);
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 一覧上の行を日付順の位置へ移動する。同じ日付の行があればその先頭、なければ日付が入る位置。
    /// </summary>
    /// <returns>移動した場合 true（既に正しい位置なら false）</returns>
    public bool MoveEntryToCorrectDatePosition(string id)
    {
        var index = Entries.FindIndex(e => e.Id == id);
        if (index < 0)
        {
            return false;
        }

        var entry = Entries[index];
        if (string.IsNullOrWhiteSpace(entry.Date))
        {
            return false;
        }

        var insertAt = FindDateSortInsertIndex(entry.Date, excludeId: id);
        if (insertAt == index)
        {
            return false;
        }

        Entries.RemoveAt(index);
        if (insertAt > index)
        {
            insertAt--;
        }

        Entries.Insert(insertAt, entry);
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private int FindDateSortInsertIndex(string isoDate, string? excludeId = null)
    {
        var sameDateIndex = -1;
        for (var i = 0; i < Entries.Count; i++)
        {
            if (excludeId is not null && Entries[i].Id == excludeId)
            {
                continue;
            }

            if (string.Equals(Entries[i].Date, isoDate, StringComparison.Ordinal))
            {
                sameDateIndex = i;
                break;
            }
        }

        if (sameDateIndex >= 0)
        {
            return sameDateIndex;
        }

        for (var i = 0; i < Entries.Count; i++)
        {
            if (excludeId is not null && Entries[i].Id == excludeId)
            {
                continue;
            }

            if (string.Compare(Entries[i].Date, isoDate, StringComparison.Ordinal) > 0)
            {
                return i;
            }
        }

        return Entries.Count;
    }

    public void ReorderEntries(IReadOnlyList<TripEntry> ordered)
    {
        if (ordered.Count != Entries.Count)
        {
            return;
        }

        var idSet = new HashSet<string>(ordered.Select(e => e.Id));
        if (idSet.Count != Entries.Count || !Entries.All(e => idSet.Contains(e.Id)))
        {
            return;
        }

        var sameOrder = true;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (Entries[i].Id != ordered[i].Id)
            {
                sameOrder = false;
                break;
            }
        }

        if (sameOrder)
        {
            return;
        }

        Entries.Clear();
        Entries.AddRange(ordered);
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ClearEntries()
    {
        Entries.Clear();
        SaveEntrySets();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public int ImportEntries(IEnumerable<TripEntry> imported) => AddEntries(imported);

    public void UpdateSettings(AppSettings settings)
    {
        Settings = settings;
        Save();
    }

    /// <summary>Suica 明細下段の日付を今日に揃える（起動時・設定表示時）。</summary>
    public void EnsureStatementDateIsToday()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        if (string.Equals(Settings.StatementDate, today, StringComparison.Ordinal))
        {
            return;
        }

        Settings.StatementDate = today;
        Save();
    }

    public void AcknowledgeReleaseNotes(string version)
    {
        Settings.ReleaseNotesAcknowledgedVersion = version.Trim();
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>モバイル Web と共通の JSON 共有用書き出し。</summary>
    public string BuildManualShareJson()
    {
        var storeClone = JsonSerializer.Deserialize<EntrySetStore>(
            JsonSerializer.Serialize(entrySetStore, JsonOptions),
            JsonOptions)!;
        var patternsClone = JsonSerializer.Deserialize<List<RoutePattern>>(
            JsonSerializer.Serialize(Patterns, JsonOptions),
            JsonOptions)!;

        var bundle = new ManualDataShareBundle
        {
            FormatVersion = 1,
            ExportedAt = DateTimeOffset.Now,
            App = "keirohi-avalonia",
            Data = new ManualDataShareData
            {
                EntrySets = storeClone,
                Patterns = patternsClone,
                FareMemory = GetFareMemory()
                    .Select(row => new FareMemoryRow
                    {
                        Departure = row.Departure,
                        Arrival = row.Arrival,
                        Amount = row.Amount,
                    })
                    .ToList(),
            },
        };
        return JsonSerializer.Serialize(bundle, JsonOptions);
    }

    /// <summary>モバイル Web 等からの JSON 共有を取り込み（設定は変更しない）。</summary>
    public void ImportManualShareJson(string json)
    {
        var bundle = JsonSerializer.Deserialize<ManualDataShareBundle>(json, JsonOptions)
            ?? throw new InvalidOperationException("JSON を読み取れませんでした。");
        if (bundle.FormatVersion != 1 || bundle.Data is null)
        {
            throw new InvalidOperationException("対応していない JSON 形式です。");
        }

        ImportManualShareData(bundle.Data);
    }

    private void ImportManualShareData(ManualDataShareData data)
    {
        if (data.EntrySets?.Sets is not { Count: > 0 })
        {
            throw new InvalidOperationException("明細セット（entrySets）が空です。");
        }

        entrySetStore = data.EntrySets;
        if (entrySetStore.Sets.All(s => s.Id != entrySetStore.ActiveSetId))
        {
            entrySetStore.ActiveSetId = entrySetStore.Sets[0].Id;
        }

        Patterns = data.Patterns ?? [];
        ReplaceFareMemory(data.FareMemory ?? []);
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private EntrySet GetActiveSet()
    {
        var active = entrySetStore.Sets.FirstOrDefault(s => s.Id == entrySetStore.ActiveSetId);
        if (active is not null)
        {
            return active;
        }

        if (entrySetStore.Sets.Count == 0)
        {
            var fallback = new EntrySet { Name = "セット 1" };
            entrySetStore.Sets.Add(fallback);
            entrySetStore.ActiveSetId = fallback.Id;
            return fallback;
        }

        entrySetStore.ActiveSetId = entrySetStore.Sets[0].Id;
        return entrySetStore.Sets[0];
    }

    private void LoadEntrySets()
    {
        var store = LoadJson<EntrySetStore>(entrySetsPath);
        if (store is { Sets.Count: > 0 })
        {
            entrySetStore = store;
            if (entrySetStore.Sets.All(s => s.Id != entrySetStore.ActiveSetId))
            {
                entrySetStore.ActiveSetId = entrySetStore.Sets[0].Id;
            }

            var refreshed = RepairLegacyEntrySetAutoNameFlags();
            refreshed |= RefreshAutoEntrySetNames();
            if (refreshed)
            {
                SaveEntrySets();
                Changed?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        var legacy = LoadJson<List<TripEntry>>(legacyEntriesPath) ?? [];
        var initial = new EntrySet
        {
            Name = "セット 1",
            Entries = legacy,
        };
        entrySetStore = new EntrySetStore
        {
            ActiveSetId = initial.Id,
            Sets = [initial],
        };
        SaveEntrySets();
    }

    private void SaveEntrySets()
    {
        foreach (var set in entrySetStore.Sets)
        {
            ApplyAutoEntrySetName(set);
        }

        SaveJson(entrySetsPath, entrySetStore);
    }

    private static void ApplyAutoEntrySetName(EntrySet set)
    {
        if (set.NameManuallySet)
        {
            return;
        }

        var auto = DateFormatHelper.FormatEntrySetAutoName(set.Entries);
        if (auto.Length > 0)
        {
            set.Name = auto;
        }
    }

    private bool RepairLegacyEntrySetAutoNameFlags()
    {
        if (entrySetStore.AutoNameLegacyUnlockApplied)
        {
            return false;
        }

        entrySetStore.AutoNameLegacyUnlockApplied = true;
        foreach (var set in entrySetStore.Sets)
        {
            set.NameManuallySet = false;
        }

        return true;
    }

    private bool RefreshAutoEntrySetNames()
    {
        var changed = false;
        foreach (var set in entrySetStore.Sets)
        {
            if (set.NameManuallySet)
            {
                continue;
            }

            var auto = DateFormatHelper.FormatEntrySetAutoName(set.Entries);
            if (auto.Length == 0)
            {
                continue;
            }

            if (!string.Equals(set.Name, auto, StringComparison.Ordinal))
            {
                set.Name = auto;
                changed = true;
            }
        }

        return changed;
    }

    private string NextEntrySetName()
    {
        var used = new HashSet<string>(entrySetStore.Sets.Select(s => s.Name), StringComparer.Ordinal);
        for (var n = entrySetStore.Sets.Count + 1; n < 1000; n++)
        {
            var candidate = $"セット {n}";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }

        return Guid.NewGuid().ToString("N")[..8];
    }

    private static bool ApplyPrintLayoutDefaultsV2(AppSettings settings)
    {
        if (settings.PrintLayoutDefaultsV2Applied)
        {
            return false;
        }

        settings.PrintLayoutDefaultsV2Applied = true;
        if (settings.PrintImageScale == 1f
            && settings.PrintOffsetXmm == 0f
            && settings.PrintOffsetYmm == 0f)
        {
            settings.PrintImageScale = 0.92f;
            settings.PrintOffsetYmm = 11f;
        }

        return true;
    }

    private static T? LoadJson<T>(string path)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch
        {
            return default;
        }
    }

    private void SaveJson<T>(string path, T value)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions));
        NotifyDataPersisted();
    }

    private void NotifyDataPersisted()
    {
        RefreshDataLastWrittenFromDisk();
        DataPersisted?.Invoke(this, EventArgs.Empty);
    }
}
