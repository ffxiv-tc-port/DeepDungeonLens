using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin.Services;
using DeepDungeonLens.Model;
using DeepDungeonLens.util;

namespace DeepDungeonLens.Service;

// 本檔假設與契約：
// - 探索統計只在本機記、只顯示，不送任何地方。所有入口只在框架執行緒呼叫（Dalamud 的背包事件也在框架執行緒發）。
// - 擊殺＝這一層看過活著的敵人 HP 變 0；開箱＝寶箱從物件表消失前 10 秒內有玩家在 5 米內，或金寶箱回報「放回寶箱」。
//   兩者都含隊友，只讀物件表的欄位、不呼叫遊戲函式、不跨幀保存物件。
// - 存檔：換層、離開深宮時序列化後交給背景寫（暫存檔→整份覆蓋），卸載時同步寫；讀不懂的舊檔先改名保留，搬不開就不寫。

public sealed class RunStatsService : IDisposable
{
    public const string FileName = "stats.json";

    // 生者秘藥、天之秘藥、正統治療劑（台服 Item 表）。
    private static readonly HashSet<uint> PotionItemIds = [20309, 23163, 38944];

    private const long ScanIntervalMs = 200;
    private const long ChestOpenWindowMs = 10_000;
    private const float ChestOpenRange = 5f;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string path;
    private readonly StatsFile data;
    private bool writeBlocked;
    private bool dirty;
    private bool flushDeferred;
    private Task? pendingWrite;
    private volatile bool writeFailLogged;
    private volatile bool writeFailed;

    private string? currentKey;
    private long lastScanMs;

    private readonly HashSet<uint> aliveEnemies = new();
    private readonly HashSet<uint> countedChests = new();
    private readonly Dictionary<uint, long> chestNearMs = new();
    private readonly HashSet<uint> chestsSeen = new();
    private readonly List<uint> chestsGone = new();
    private readonly List<Vector3> playerPositions = new(8);

    /// <summary>這次進場的計數；<see cref="SessionKey"/>＝它屬於哪個深宮（還沒進過＝null）。</summary>
    public StatCounters Session { get; private set; } = new();
    public string? SessionKey { get; private set; }

    // 本次登入的計數，依深宮分開；登入角色時清空（插件中途載入＝從載入起算），不存檔。
    private readonly Dictionary<string, StatCounters> login = new();

    public readonly HoardAchievement Achievement = new();

    public RunStatsService()
    {
        path = Path.Combine(PluginService.PluginInterface.GetPluginConfigDirectory(), FileName);
        data = Load();
    }

    public void Start()
    {
        PluginService.GameInventory.ItemChangedExplicit += OnItemChanged;
        PluginService.GameInventory.ItemRemovedExplicit += OnItemRemoved;
        PluginService.ClientState.Login += OnLogin;
    }

    public void Dispose()
    {
        PluginService.GameInventory.ItemChangedExplicit -= OnItemChanged;
        PluginService.GameInventory.ItemRemovedExplicit -= OnItemRemoved;
        PluginService.ClientState.Login -= OnLogin;

        try
        {
            pendingWrite?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // 背景寫自己記過失敗。
        }

        if ((dirty || flushDeferred || writeFailed) && pendingWrite is not { IsCompleted: false })
            TryWrite(Serialize());
    }

    public DungeonStats? Get(string key) => data.Dungeons.GetValueOrDefault(key);

    /// <summary>這次登入還沒進過這個深宮＝null。</summary>
    public StatCounters? GetLogin(string key) => login.GetValueOrDefault(key);

    /// <summary>現在人在這個深宮裡。</summary>
    public bool IsCurrent(string key) => currentKey == key;

    public LegacyHoardFarmStats? LegacyHoardFarm => data.Legacy?.HoardFarm;

    private void OnLogin() => login.Clear();

    /// <summary>取代、不累加。回 false＝統計檔這次不能寫。</summary>
    public bool SetLegacyHoardFarm(LegacyHoardFarmStats stats)
    {
        if (writeBlocked) return false;
        (data.Legacy ??= new LegacyStats()).HoardFarm = stats;
        dirty = true;
        Flush();
        return true;
    }

    /// <summary>歸零這個深宮的累計與本次登入計數；每層用時、最高樓層與舊 HoardFarm 的數字不動。</summary>
    public void ResetCounters(string key)
    {
        login.Remove(key);
        if (!data.Dungeons.TryGetValue(key, out var d)) return;
        d.Total = new StatCounters();
        dirty = true;
        Flush();
    }

    private DungeonStats? Current => currentKey == null ? null : GetOrAdd(currentKey);

    private DungeonStats GetOrAdd(string key)
    {
        if (!data.Dungeons.TryGetValue(key, out var d))
        {
            d = new DungeonStats();
            data.Dungeons[key] = d;
        }

        return d;
    }

    private void Bump(Action<StatCounters> change)
    {
        var current = Current;
        if (current == null) return;
        change(Session);
        change(current.Total);
        if (!login.TryGetValue(currentKey!, out var sinceLogin))
            login[currentKey!] = sinceLogin = new StatCounters();
        change(sinceLogin);
        dirty = true;
    }

    /// <param name="continuing">同一個副本內換梯段（不重設本次進場的計數）。</param>
    public void OnEnter(int contentId, int floor, bool continuing)
    {
        currentKey = DungeonKeys.FromContentId(contentId);
        if (!continuing || SessionKey != currentKey)
        {
            Session = new StatCounters();
            SessionKey = currentKey;
        }

        ResetFloorTracking();
        OnFloorReached(floor);
    }

    public void OnExit()
    {
        currentKey = null;
        ResetFloorTracking();
        Flush();
    }

    public void OnFloorReached(int floor)
    {
        var current = Current;
        if (current == null || floor <= current.BestFloor) return;
        current.BestFloor = floor;
        dirty = true;
    }

    /// <param name="completed">看到它換到下一層（含換梯段到下一組第一層）。</param>
    /// <param name="trusted">這一層的開始時間是親眼看到的（不是插件中途載入才開始算）。</param>
    public void OnFloorLeft(int floor, int seconds, bool completed, bool trusted)
    {
        var current = Current;
        if (current == null || seconds < 0) return;

        Bump(c => c.Seconds += seconds);
        if (completed)
        {
            Bump(static c => c.FloorsCleared++);
            if (trusted && seconds is > 0 and <= 3600)
            {
                if (!current.Floors.TryGetValue(floor, out var stat))
                {
                    stat = new FloorTimeStat();
                    current.Floors[floor] = stat;
                }

                stat.Add(seconds);
            }
        }

        dirty = true;
        ResetFloorTracking();
        Flush();
    }

    public void OnPomandersUsed(int count) { if (count > 0) Bump(c => c.Pomanders += count); }
    public void OnMagiciteUsed(int count) { if (count > 0) Bump(c => c.Magicite += count); }
    public void OnTrapTriggered() => Bump(static c => c.Traps++);
    public void OnRevive() => Bump(static c => c.Revives++);

    public void OnHoardFound()
    {
        Bump(static c => c.HoardFound++);
        Achievement.MarkStale();
    }

    public void OnHoardSensed(bool onFloor)
    {
        if (onFloor) Bump(static c => c.HoardYes++);
        else Bump(static c => c.HoardNo++);
    }

    private void ResetFloorTracking()
    {
        aliveEnemies.Clear();
        countedChests.Clear();
        chestNearMs.Clear();
    }

    /// <summary>每幀呼叫（內部每 200 毫秒掃一次物件表）；只在深宮追蹤就緒時呼叫。</summary>
    public void Tick(FloorDetails floor)
    {
        if (currentKey == null) return;
        var now = Environment.TickCount64;
        if (now - lastScanMs < ScanIntervalMs) return;
        lastScanMs = now;

        // 讀取畫面前後物件表會整批清空，那時的「消失」不是被打開。
        if (PluginService.Condition[ConditionFlag.BetweenAreas] || PluginService.Condition[ConditionFlag.BetweenAreas51]
            || PluginService.ObjectTable.LocalPlayer == null)
            return;

        playerPositions.Clear();
        foreach (var obj in PluginService.ObjectTable)
            if (obj.ObjectKind == ObjectKind.Player)
                playerPositions.Add(obj.Position);

        chestsSeen.Clear();
        foreach (var obj in PluginService.ObjectTable)
        {
            if (obj.ObjectKind == ObjectKind.BattleNpc)
            {
                if (obj.SubKind == (byte)BattleNpcSubKind.Enemy && obj is ICharacter ch && ch.MaxHp > 0)
                {
                    var id = obj.EntityId;
                    if (ch.CurrentHp > 0) aliveEnemies.Add(id);
                    else if (aliveEnemies.Remove(id)) Bump(static c => c.Kills++);
                }

                continue;
            }

            var baseId = obj.BaseId;
            if (baseId == DataIds.AccursedHoardCoffer || !DataIds.IsChestBaseId(baseId)) continue;

            var chestId = obj.EntityId;
            chestsSeen.Add(chestId);
            if (floor.DoubleChests.ContainsKey(chestId) && countedChests.Add(chestId))
                Bump(static c => c.Chests++);

            var pos = obj.Position;
            foreach (var p in playerPositions)
                if (Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(pos.X, pos.Z)) <= ChestOpenRange)
                {
                    chestNearMs[chestId] = now;
                    break;
                }

            chestNearMs.TryAdd(chestId, long.MinValue / 2);
        }

        chestsGone.Clear();
        foreach (var (id, nearMs) in chestNearMs)
            if (!chestsSeen.Contains(id))
            {
                chestsGone.Add(id);
                if (now - nearMs <= ChestOpenWindowMs && countedChests.Add(id))
                    Bump(static c => c.Chests++);
            }

        foreach (var id in chestsGone)
            chestNearMs.Remove(id);
    }

    private void OnItemChanged(InventoryItemChangedArgs args)
    {
        try
        {
            if (currentKey == null || !PotionItemIds.Contains(args.Item.BaseItemId)) return;
            var used = args.OldItemState.Quantity - args.Item.Quantity;
            if (used > 0 && args.OldItemState.BaseItemId == args.Item.BaseItemId)
                Bump(c => c.Potions += used);
        }
        catch (Exception e)
        {
            ErrorOnce.Log(e, "統計藥水時發生例外");
        }
    }

    private void OnItemRemoved(InventoryItemRemovedArgs args)
    {
        try
        {
            if (currentKey == null || !PotionItemIds.Contains(args.Item.BaseItemId)) return;
            var used = args.Item.Quantity;
            if (used > 0) Bump(c => c.Potions += used);
        }
        catch (Exception e)
        {
            ErrorOnce.Log(e, "統計藥水時發生例外");
        }
    }

    /// <summary>有沒落地的改動就序列化交給背景寫；前一次還沒寫完就延後到下一次 <see cref="Flush"/>。</summary>
    public void Flush()
    {
        if (!dirty && !flushDeferred && !writeFailed) return;
        if (pendingWrite is { IsCompleted: false })
        {
            flushDeferred = true;
            return;
        }

        flushDeferred = false;
        writeFailed = false;
        dirty = false;
        var bytes = Serialize();
        pendingWrite = Task.Run(() =>
        {
            if (!TryWrite(bytes)) writeFailed = true;
        });
    }

    private byte[] Serialize() => JsonSerializer.SerializeToUtf8Bytes(data, JsonOptions);

    private StatsFile Load()
    {
        if (!File.Exists(path)) return new StatsFile();
        try
        {
            var loaded = JsonSerializer.Deserialize<StatsFile>(File.ReadAllBytes(path), JsonOptions);
            if (loaded?.Dungeons != null) return loaded;
            throw new InvalidDataException("檔案內容是空的");
        }
        catch (Exception e)
        {
            var aside = $"{path}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            try
            {
                File.Move(path, aside);
                PluginService.PluginLog.Warning($"DeepDungeonLens：探索統計讀取失敗（{e.Message}），原檔改名為 {Path.GetFileName(aside)}，從空的開始。");
            }
            catch (Exception moveError)
            {
                writeBlocked = true;
                PluginService.PluginLog.Warning($"DeepDungeonLens：探索統計讀取失敗（{e.Message}），原檔改名也失敗（{moveError.Message}）；這次不寫檔，原檔不會被覆蓋。");
            }

            return new StatsFile();
        }
    }

    // 背景執行緒與卸載都會呼叫；只碰傳進來的 bytes。永不擲例外。
    private bool TryWrite(byte[] bytes)
    {
        if (writeBlocked) return false;
        var temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(true);
            }

            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e)
        {
            if (!writeFailLogged)
            {
                writeFailLogged = true;
                PluginService.PluginLog.Warning($"DeepDungeonLens：探索統計寫入失敗（{e.Message}），原檔不變，之後換層時重試。");
            }

            try
            {
                File.Delete(temp);
            }
            catch
            {
                // 暫存檔刪不掉不影響原檔。
            }

            return false;
        }
    }
}
