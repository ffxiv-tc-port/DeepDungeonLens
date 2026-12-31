using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace DeepDungeonLens.Locations;

// DD-06 陷阱／寶藏位置庫。取代 PalacePal 的 EF Core sqlite（改寫自 PalacePal（AGPL-3.0）Floors/*，有修改）。
// - 本機位置（看過、踩過、匯入，與「下載後親眼看過」的）存 locations.json；沒看過的下載點只放記憶體，每次進區重新下載（同 PalacePal 離線模式會清掉沒看過的下載點）。
// - 除 GetSnapshot 外只在 framework 執行緒呼叫；IPC 只讀 GetSnapshot() 回的不可變快照。
// - 寫檔同 ConfirmedLocationStore：背景執行緒只碰深拷貝、.tmp 寫完讀回驗筆數再取代；讀不懂的原檔先改名保留。
// - 同一點＝同區同類、座標 ×5 取整相同（PalacePal PalaceMath 的判準），以此為索引鍵。

internal enum ELocationType
{
    Trap = 1,
    Hoard = 2,
}

/// <summary>數值與 PalacePal 的 ClientLocation.ESource 相同（匯出檔直接沿用）。</summary>
internal enum ELocationSource
{
    Unknown = 0,
    SeenLocally = 1,
    ExplodedLocally = 2,
    Import = 3,
    Download = 4,
}

internal sealed class PersistentLocation
{
    public required ELocationType Type { get; init; }
    public required Vector3 Position { get; init; }
    public ELocationSource Source { get; init; }
    public bool Seen { get; set; }

    /// <summary>Palantir 回報次數；-1＝不是下載來的或不知道。</summary>
    public int CommunityConfirmations { get; set; } = -1;
}

internal static class CommunityThreshold
{
    public const int Max = 10;

    public static bool Hides(bool fromDownload, bool seen, bool coveredByConfirmed, int confirmations, int threshold)
        => fromDownload && !seen && !coveredByConfirmed && confirmations >= 0 && confirmations < threshold;
}

internal sealed class StoredLocation
{
    public ELocationType Type { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public ELocationSource Source { get; set; }
    public bool Seen { get; set; }
    public int CommunityConfirmations { get; set; } = -1;
}

internal sealed class LocationFile
{
    public int Version { get; set; } = 1;
    public Dictionary<ushort, List<StoredLocation>> Territories { get; set; } = new();
}

/// <summary>一個區域的不可變快照。IPC 讀 <see cref="Traps"/>／<see cref="Hoards"/>，繪製讀 Faint*／Solid*。</summary>
internal sealed class TerritorySnapshot
{
    public static readonly TerritorySnapshot Empty = new([], [], [], [], [], []);

    public TerritorySnapshot(Vector3[] traps, Vector3[] hoards, Vector3[] faintTraps, Vector3[] faintHoards,
        Vector3[] solidTraps, Vector3[] solidHoards)
    {
        Traps = traps;
        Hoards = hoards;
        FaintTraps = faintTraps;
        FaintHoards = faintHoards;
        SolidTraps = solidTraps;
        SolidHoards = solidHoards;
    }

    /// <summary>位置庫全部（下載＋本機），扣掉回報次數未達門檻的下載點；同 PalacePal.GetTrapLocations。</summary>
    public Vector3[] Traps { get; }
    public Vector3[] Hoards { get; }

    /// <summary>上面扣掉我方確認庫已涵蓋的（淡色層）。</summary>
    public Vector3[] FaintTraps { get; }
    public Vector3[] FaintHoards { get; }

    /// <summary>我方確認庫（實色層）。</summary>
    public Vector3[] SolidTraps { get; }
    public Vector3[] SolidHoards { get; }
}

internal sealed class LocationDatabase : IDisposable
{
    public const string FileName = "locations.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string path;
    private readonly Action<string> logInfo;
    private readonly Action<string> logWarning;

    private readonly Dictionary<ushort, List<PersistentLocation>> local = new();
    private readonly Dictionary<ushort, List<PersistentLocation>> downloaded = new();
    private readonly Dictionary<Key, PersistentLocation> localIndex = new();
    private readonly Dictionary<Key, PersistentLocation> downloadedIndex = new();

    private volatile Dictionary<ushort, TerritorySnapshot> snapshots = new();

    private int version;
    private volatile int persistedVersion;
    private Task? pendingWrite;
    private bool flushDeferred;
    private bool originalStuck;
    private bool disposed;

    private readonly record struct Key(ushort Territory, ELocationType Type, int X, int Y, int Z)
    {
        public static Key Of(ushort territory, ELocationType type, Vector3 p)
        {
            p *= 5f;
            return new Key(territory, type, (int)p.X, (int)p.Y, (int)p.Z);
        }
    }

    public LocationDatabase(string path, Action<string> logInfo, Action<string> logWarning)
    {
        this.path = path;
        this.logInfo = logInfo;
        this.logWarning = logWarning;
        var file = Load();
        foreach (var (territory, list) in file.Territories)
        {
            if (list == null) continue;
            foreach (var s in list)
            {
                if (s == null || !IsUsable(s.Type, s.X, s.Y, s.Z)) continue;
                AddLocal(territory, new PersistentLocation
                {
                    Type = s.Type,
                    Position = new Vector3(s.X, s.Y, s.Z),
                    Source = s.Source,
                    Seen = s.Seen,
                    CommunityConfirmations = s.CommunityConfirmations,
                });
            }
        }
    }

    public int LocalCount => localIndex.Count;
    public int DownloadedCount => downloadedIndex.Count;

    /// <summary>任何執行緒都可讀；沒有這一區回 <see cref="TerritorySnapshot.Empty"/>。</summary>
    public TerritorySnapshot GetSnapshot(ushort territory)
        => snapshots.TryGetValue(territory, out var s) ? s : TerritorySnapshot.Empty;

    public int CountFor(ushort territory)
        => (local.TryGetValue(territory, out var l) ? l.Count : 0) + (downloaded.TryGetValue(territory, out var d) ? d.Count : 0);

    private static bool IsUsable(ELocationType type, float x, float y, float z)
        => type is ELocationType.Trap or ELocationType.Hoard && float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z)
           && MathF.Abs(x) < 4096f && MathF.Abs(y) < 4096f && MathF.Abs(z) < 4096f;

    private bool AddLocal(ushort territory, PersistentLocation location)
    {
        var key = Key.Of(territory, location.Type, location.Position);
        if (!localIndex.TryAdd(key, location)) return false;
        if (!local.TryGetValue(territory, out var list))
            local[territory] = list = new List<PersistentLocation>();
        list.Add(location);
        return true;
    }

    /// <summary>
    /// 這一幀看得到（或踩到）的實體。已在本機庫＝標成看過；是下載點＝搬進本機庫並標成看過；都不是＝新增。
    /// 回 true＝本機庫有變（呼叫端要重建該區快照並 <see cref="FlushIfDirty"/>）。
    /// </summary>
    public bool ObserveVisible(ushort territory, ELocationType type, Vector3 position, ELocationSource source)
    {
        var key = Key.Of(territory, type, position);
        if (localIndex.TryGetValue(key, out var existing))
        {
            if (existing.Seen) return false;
            existing.Seen = true;
            version++;
            return true;
        }

        if (downloadedIndex.Remove(key, out var dl))
        {
            downloaded[territory].Remove(dl);
            dl.Seen = true;
            AddLocal(territory, dl);
            version++;
            return true;
        }

        AddLocal(territory, new PersistentLocation { Type = type, Position = position, Source = source, Seen = true });
        version++;
        logInfo($"DeepDungeonLens：位置庫新增 1 點（區域 {territory}、{type}、來源 {source}、座標 {position.X:F1},{position.Y:F1},{position.Z:F1}），本區共 {CountFor(territory)} 點。");
        return true;
    }

    /// <summary>
    /// 套用一次 Palantir 下載：與本機庫同一點的只更新回報次數（取大），其餘整份取代這一區的下載點。
    /// 回傳（下載點數, 對到本機庫的點數）。
    /// </summary>
    public (int Downloaded, int Matched) ApplyDownload(ushort territory, IReadOnlyList<PersistentLocation> markers)
    {
        if (downloaded.Remove(territory, out var old))
            foreach (var o in old)
                downloadedIndex.Remove(Key.Of(territory, o.Type, o.Position));

        var list = new List<PersistentLocation>(markers.Count);
        int matched = 0;
        foreach (var m in markers)
        {
            var key = Key.Of(territory, m.Type, m.Position);
            if (localIndex.TryGetValue(key, out var existing))
            {
                matched++;
                int c = Math.Max(existing.CommunityConfirmations, m.CommunityConfirmations);
                if (c != existing.CommunityConfirmations)
                {
                    existing.CommunityConfirmations = c;
                    version++;
                }

                continue;
            }

            if (downloadedIndex.TryGetValue(key, out var dup))
            {
                // 同一格多筆：次數只增不減，取大。
                dup.CommunityConfirmations = Math.Max(dup.CommunityConfirmations, m.CommunityConfirmations);
                continue;
            }

            downloadedIndex[key] = m;
            list.Add(m);
        }

        if (list.Count > 0) downloaded[territory] = list;
        return (list.Count, matched);
    }

    /// <summary>離線模式不留沒看過的下載點。回傳清掉幾點。</summary>
    public int ClearDownloaded()
    {
        int n = downloadedIndex.Count;
        downloaded.Clear();
        downloadedIndex.Clear();
        return n;
    }

    /// <summary>
    /// 匯入 pp_sqlite_export.py 的輸出（只讀該檔）：只收「看過」或「非下載來源」的列（沒看過的下載點換區會重新下載）。
    /// 回傳（新增, 標成看過, 略過）。
    /// </summary>
    public (int Added, int MarkedSeen, int Skipped) Import(LocationFile file)
    {
        int added = 0, seen = 0, skipped = 0;
        foreach (var (territory, list) in file.Territories)
        {
            if (list == null) continue;
            foreach (var s in list)
            {
                if (s == null || !IsUsable(s.Type, s.X, s.Y, s.Z) || (s.Source == ELocationSource.Download && !s.Seen))
                {
                    skipped++;
                    continue;
                }

                var pos = new Vector3(s.X, s.Y, s.Z);
                var key = Key.Of(territory, s.Type, pos);
                if (localIndex.TryGetValue(key, out var existing))
                {
                    if (s.Seen && !existing.Seen)
                    {
                        existing.Seen = true;
                        seen++;
                    }
                    else skipped++;

                    continue;
                }

                if (downloadedIndex.Remove(key, out var dl))
                    downloaded[territory].Remove(dl);

                AddLocal(territory, new PersistentLocation
                {
                    Type = s.Type,
                    Position = pos,
                    Source = s.Source == ELocationSource.Unknown ? ELocationSource.Import : s.Source,
                    Seen = s.Seen,
                    CommunityConfirmations = Math.Max(s.CommunityConfirmations, dl?.CommunityConfirmations ?? -1),
                });
                added++;
            }
        }

        if (added + seen > 0) version++;
        return (added, seen, skipped);
    }

    /// <summary>讀匯入檔（共用讀取，不改原檔）；讀不懂就擲例外。</summary>
    public static LocationFile ReadForImport(string importPath)
    {
        using var fs = new FileStream(importPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<LocationFile>(fs, JsonOptions) ?? throw new InvalidDataException("檔案內容是空的");
    }

    /// <summary>重建一區的快照。<paramref name="isConfirmed"/>＝我方確認庫是否涵蓋該點；門檻 0＝全部顯示。</summary>
    public void Rebuild(ushort territory, ConfirmedLocationStore confirmed, int trapThreshold, int hoardThreshold)
    {
        var traps = new List<Vector3>();
        var hoards = new List<Vector3>();
        var faintTraps = new List<Vector3>();
        var faintHoards = new List<Vector3>();
        Collect(local, territory, confirmed, trapThreshold, hoardThreshold, traps, hoards, faintTraps, faintHoards);
        Collect(downloaded, territory, confirmed, trapThreshold, hoardThreshold, traps, hoards, faintTraps, faintHoards);

        var solidTraps = new List<Vector3>();
        var solidHoards = new List<Vector3>();
        foreach (var c in confirmed.GetLocations(territory))
            (c.Type == EConfirmedKind.Trap ? solidTraps : solidHoards).Add(c.Position);

        var next = new Dictionary<ushort, TerritorySnapshot>(snapshots)
        {
            [territory] = new TerritorySnapshot(traps.ToArray(), hoards.ToArray(), faintTraps.ToArray(), faintHoards.ToArray(),
                solidTraps.ToArray(), solidHoards.ToArray()),
        };
        snapshots = next;
    }

    /// <summary>有資料的區域（本機、下載、確認庫）全部重建。</summary>
    public void RebuildAll(ConfirmedLocationStore confirmed, IEnumerable<ushort> confirmedTerritories, int trapThreshold,
        int hoardThreshold)
    {
        var all = new HashSet<ushort>(local.Keys);
        all.UnionWith(downloaded.Keys);
        all.UnionWith(confirmedTerritories);
        all.UnionWith(snapshots.Keys);
        foreach (var t in all)
            Rebuild(t, confirmed, trapThreshold, hoardThreshold);
    }

    private static void Collect(Dictionary<ushort, List<PersistentLocation>> source, ushort territory,
        ConfirmedLocationStore confirmed, int trapThreshold, int hoardThreshold, List<Vector3> traps, List<Vector3> hoards,
        List<Vector3> faintTraps, List<Vector3> faintHoards)
    {
        if (!source.TryGetValue(territory, out var list)) return;
        foreach (var l in list)
        {
            var kind = l.Type == ELocationType.Trap ? EConfirmedKind.Trap : EConfirmedKind.Hoard;
            bool covered = confirmed.IsConfirmed(territory, kind, l.Position);
            int threshold = l.Type == ELocationType.Trap ? trapThreshold : hoardThreshold;
            if (CommunityThreshold.Hides(l.Source == ELocationSource.Download, l.Seen, covered, l.CommunityConfirmations, threshold))
                continue;

            (l.Type == ELocationType.Trap ? traps : hoards).Add(l.Position);
            if (!covered)
                (l.Type == ELocationType.Trap ? faintTraps : faintHoards).Add(l.Position);
        }
    }

    #region 寫檔

    public void FlushIfDirty()
    {
        if (disposed || version == persistedVersion) return;
        if (pendingWrite is { IsCompleted: false })
        {
            flushDeferred = true;
            return;
        }

        flushDeferred = false;
        int v = version;
        var copy = CloneLocal();
        pendingWrite = Task.Run(() =>
        {
            if (TrySave(copy)) persistedVersion = v;
        });
    }

    public void FlushIfDeferred()
    {
        if (flushDeferred && pendingWrite is { IsCompleted: true })
            FlushIfDirty();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var pending = pendingWrite;
        try
        {
            if (pending != null && !pending.Wait(ConfirmedLocationStore.DisposeWait))
            {
                logWarning("DeepDungeonLens：位置庫的背景寫入沒有在時限內完成，卸載時不再寫；最後一批變動可能沒有存進檔案。");
                return;
            }
        }
        catch (AggregateException)
        {
            // 背景寫入自己會記失敗；這裡照常補寫最新內容。
        }

        if (version != persistedVersion && TrySave(CloneLocal()))
            persistedVersion = version;
    }

    private LocationFile CloneLocal()
    {
        var file = new LocationFile();
        foreach (var (territory, list) in local)
        {
            var copy = new List<StoredLocation>(list.Count);
            foreach (var l in list)
            {
                copy.Add(new StoredLocation
                {
                    Type = l.Type,
                    X = l.Position.X,
                    Y = l.Position.Y,
                    Z = l.Position.Z,
                    Source = l.Source,
                    Seen = l.Seen,
                    CommunityConfirmations = l.CommunityConfirmations,
                });
            }

            file.Territories[territory] = copy;
        }

        return file;
    }

    private static int TotalCount(LocationFile file)
    {
        int n = 0;
        foreach (var list in file.Territories.Values) n += list?.Count ?? 0;
        return n;
    }

    private LocationFile Load()
    {
        if (!File.Exists(path)) return new LocationFile();
        try
        {
            var loaded = JsonSerializer.Deserialize<LocationFile>(File.ReadAllBytes(path), JsonOptions);
            if (loaded?.Territories != null) return loaded;
            throw new InvalidDataException("檔案內容是空的");
        }
        catch (Exception e)
        {
            originalStuck = !TrySetAside(out var result);
            logWarning($"DeepDungeonLens：位置庫讀取失敗（{e.Message}），" + (originalStuck
                ? $"原檔改名也失敗（{result}），從空的開始；寫入前會再試一次改名，搬不開就不寫，原檔不會被覆蓋。"
                : $"原檔改名為 {result}，從空的開始。"));
            return new LocationFile();
        }
    }

    private bool TrySetAside(out string result)
    {
        result = $"{path}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
        try
        {
            if (File.Exists(path)) File.Move(path, result);
            return true;
        }
        catch (Exception e)
        {
            result = e.Message;
            return false;
        }
    }

    // 背景執行緒與 Dispose 都會呼叫；只讀參數（深拷貝）。永不擲例外。
    private bool TrySave(LocationFile data)
    {
        if (originalStuck)
        {
            if (!TrySetAside(out var moved)) return false;
            originalStuck = false;
            logWarning($"DeepDungeonLens：位置庫先前讀不進來的原檔已改名為 {moved}，恢復正常寫入。");
        }

        var temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(data, JsonOptions);
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(true);
            }

            var verify = JsonSerializer.Deserialize<LocationFile>(File.ReadAllBytes(temp), JsonOptions);
            int expected = TotalCount(data), actual = verify?.Territories != null ? TotalCount(verify) : 0;
            if (actual != expected)
                throw new InvalidDataException($"暫存檔讀回 {actual} 點，預期 {expected} 點");

            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e)
        {
            logWarning($"DeepDungeonLens：位置庫寫入失敗（{e.Message}），原檔不變，下次有變動時重試。");
            try { File.Delete(temp); }
            catch { /* 暫存檔刪不掉不影響原檔。 */ }
            return false;
        }
    }

    #endregion
}
