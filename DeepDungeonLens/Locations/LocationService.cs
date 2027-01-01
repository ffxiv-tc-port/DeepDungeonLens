using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using DeepDungeonLens.Model;
using DeepDungeonLens.Service;
using DeepDungeonLens.util;

namespace DeepDungeonLens.Locations;

// DD-06～08 的每幀流程與疊加層（取代 PalacePal 經 Splatoon 畫的陷阱／寶藏標記）。改寫自 PalacePal（AGPL-3.0）Floors/FrameworkService.cs，有修改。
// - OnUpdate（framework）與 OnDraw（繪製）同在主執行緒；只存座標與 ID，不跨幀保存任何物件表包裝或原生指標。
// - 閘門（Active）：總開關開、PalacePal 不在線、在深宮且不在讀取中、角色已載入。閘門關＝不記錄、不畫、可見快照清空、hook 停用；Palantir 下載結果照樣收（只是資料），IPC 照樣讀已存的位置。
// - 物件掃描與 ESPService 分開跑：兩者閘門不同（NecroLens 在線時 ESP 停、這裡不停）。
// - 疊加層只畫陷阱與受詛咒藏寶箱的「可能位置」（淡色）與我方確認點（實色）；銀／金箱、出口、陷阱種類由 ESP 疊加層負責。

/// <summary>本層已觸發過的陷阱；水平 2 米內視為同一個（同 BossModReborn「踩過的陷阱本層不再閃避」）。只存座標、不存檔。</summary>
internal sealed class SteppedTrapState
{
    public const float Radius = 2f;

    private readonly List<Vector3> positions = new();

    public int Count => positions.Count;
    public int Floor { get; private set; }

    public bool Add(Vector3 position, int floor)
    {
        if (Floor != floor)
        {
            positions.Clear();
            Floor = floor;
        }

        if (Covers(position)) return false;
        positions.Add(position);
        return true;
    }

    public bool Covers(Vector3 position)
    {
        foreach (var p in positions)
        {
            float dx = p.X - position.X, dz = p.Z - position.Z;
            if (dx * dx + dz * dz <= Radius * Radius) return true;
        }

        return false;
    }

    public void CopyTo(List<Vector2> dst)
    {
        dst.Clear();
        foreach (var p in positions) dst.Add(new Vector2(p.X, p.Z));
    }

    /// <summary>樓層已知且與記錄時不同就清空；讀成 0（載入中）不算換層。回傳清掉幾點。</summary>
    public int OnFloor(int floor) => floor == 0 || floor == Floor || positions.Count == 0 ? 0 : Clear();

    public int Clear()
    {
        int n = positions.Count;
        positions.Clear();
        Floor = 0;
        return n;
    }
}

/// <summary>「上一幀物件表裡真的有的」已現形陷阱與受詛咒藏寶箱。不可變；只有時間戳在內容不變時往前推。</summary>
internal sealed class VisibleLocationSnapshot
{
    private long capturedAtTicks;

    public VisibleLocationSnapshot(ushort territory, int floor, Vector3[] traps, Vector3[] hoards, long ticks)
    {
        Territory = territory;
        Floor = floor;
        Traps = traps;
        Hoards = hoards;
        capturedAtTicks = ticks;
    }

    public ushort Territory { get; }
    public int Floor { get; }
    public Vector3[] Traps { get; }
    public Vector3[] Hoards { get; }
    public long CapturedAtTicks => Volatile.Read(ref capturedAtTicks);

    public void Touch(long ticks) => Volatile.Write(ref capturedAtTicks, ticks);

    public bool SameContent(ushort territory, int floor, List<Vector3> traps, List<Vector3> hoards)
        => Territory == territory && Floor == floor && Same(Traps, traps) && Same(Hoards, hoards);

    private static bool Same(Vector3[] a, List<Vector3> b)
    {
        if (a.Length != b.Count) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }
}

internal sealed class LocationService : IDisposable
{
    private const int EventObjectStartIndex = 246;
    private const float MarkerRadius = 1.7f;
    private const int MarkerSegments = 24;
    private const float FillAlpha = 50f / 255f;

    private readonly TrapEffectHook trapHook = new();
    private readonly SteppedTrapState stepped = new();
    private readonly Dictionary<ushort, bool> downloadStarted = new();

    private readonly List<Vector3> visibleTraps = new();
    private readonly List<Vector3> visibleHoards = new();
    private readonly List<Vector3> triggered = new();
    private readonly Vector2[] circle = new Vector2[MarkerSegments];

    private volatile VisibleLocationSnapshot? visible;
    private ushort lastTerritory;
    private int lastTrapThreshold = -1;
    private int lastHoardThreshold = -1;
    private bool active;
    private bool started;

    public LocationService()
    {
        var dir = PluginInterface.GetPluginConfigDirectory();
        Database = new LocationDatabase(Path.Combine(dir, LocationDatabase.FileName),
            m => PluginLog.Information(m), m => PluginLog.Warning(m));
        Confirmed = new ConfirmedLocationStore(Path.Combine(dir, ConfirmedLocationStore.FileName),
            m => PluginLog.Information(m), m => PluginLog.Warning(m));
        Downloader = new PalantirDownloader();
        RebuildAllSnapshots();
        PluginLog.Information($"[DeepDungeonLens] 位置庫載入：本機 {Database.LocalCount} 點；我方確認庫 {Confirmed.FilePath}。");
    }

    public LocationDatabase Database { get; }
    public ConfirmedLocationStore Confirmed { get; }
    public PalantirDownloader Downloader { get; }

    /// <summary>任何執行緒可讀；null＝不知道（不在深宮、閘門關、剛換區）。</summary>
    public VisibleLocationSnapshot? Visible => visible;

    /// <summary>設定頁列上用：踩到陷阱偵測的狀態。</summary>
    public string TrapHookStatus =>
        trapHook.Unavailable ? "找不到函式，已停用" : trapHook.Enabled ? "運作中" : "待命（不在深宮或已關閉）";

    public void Start()
    {
        Framework.Update += OnUpdate;
        PluginInterface.UiBuilder.Draw += OnDraw;
        started = true;
    }

    public void Dispose()
    {
        if (started)
        {
            Framework.Update -= OnUpdate;
            PluginInterface.UiBuilder.Draw -= OnDraw;
        }

        trapHook.Dispose();
        Downloader.Dispose();
        Database.Dispose();
        Confirmed.Dispose();
        visible = null;
    }

    /// <summary>匯入或改門檻後呼叫（framework／繪製執行緒）。</summary>
    public void RebuildAllSnapshots()
    {
        lastTrapThreshold = Math.Clamp(Config.CommunityTrapThreshold, 0, CommunityThreshold.Max);
        lastHoardThreshold = Math.Clamp(Config.CommunityHoardThreshold, 0, CommunityThreshold.Max);
        Database.RebuildAll(Confirmed, Confirmed.KnownTerritories(), lastTrapThreshold, lastHoardThreshold);
    }

    /// <summary>切到離線模式時呼叫：不留沒看過的下載點。</summary>
    public void OnModeChanged()
    {
        if ((PalantirMode)Config.PalantirMode == PalantirMode.OnlineDownloadOnly) return;
        int n = Database.ClearDownloaded();
        downloadStarted.Clear();
        if (n > 0) PluginLog.Information($"[DeepDungeonLens] 已離開線上模式，清掉 {n} 個沒看過的下載點。");
        RebuildAllSnapshots();
    }

    private bool ComputeActive()
    {
        if (!Config.EnableLocations || LegacyGate.PalacePalLoaded || !DeepDungeonUtil.InDeepDungeon) return false;
        if (Condition[ConditionFlag.BetweenAreas] || Condition[ConditionFlag.BetweenAreas51] ||
            Condition[ConditionFlag.LoggingOut]) return false;
        return ObjectTable.LocalPlayer != null;
    }

    private void OnUpdate(IFramework framework)
    {
        try
        {
            Database.FlushIfDeferred();
            Confirmed.FlushIfDeferred();
            DrainDownloads();

            ushort territory = ClientState.TerritoryType;
            if (territory != lastTerritory)
                OnTerritoryChanged(territory);

            int trapThreshold = Math.Clamp(Config.CommunityTrapThreshold, 0, CommunityThreshold.Max);
            int hoardThreshold = Math.Clamp(Config.CommunityHoardThreshold, 0, CommunityThreshold.Max);
            if (trapThreshold != lastTrapThreshold || hoardThreshold != lastHoardThreshold)
                RebuildAllSnapshots();

            active = ComputeActive();
            trapHook.SetArmed(active && Config.RecordTriggeredTraps);
            if (!active)
            {
                visible = null;
                // Clear() 即使是空的也會配置新節點，這裡每幀都會走到。
                if (!trapHook.TriggeredPositions.IsEmpty)
                    trapHook.TriggeredPositions.Clear();
                return;
            }

            var dungeon = DungeonService;
            int floor = dungeon.Ready ? dungeon.FloorDetails.CurrentFloor : 0;
            int cleared = stepped.OnFloor(floor);
            if (cleared > 0 && Config.HideSteppedTraps)
                PluginLog.Information($"[DeepDungeonLens] 換層，恢復顯示因踩到陷阱而在上一層隱藏的陷阱標記（{cleared} 處觸發點）。");

            MaybeStartDownload(territory);
            Scan();
            CaptureVisible(territory, floor);

            bool changed = false;
            foreach (var p in visibleTraps) changed |= Database.ObserveVisible(territory, ELocationType.Trap, p, ELocationSource.SeenLocally);
            foreach (var p in visibleHoards) changed |= Database.ObserveVisible(territory, ELocationType.Hoard, p, ELocationSource.SeenLocally);
            foreach (var p in triggered) changed |= Database.ObserveVisible(territory, ELocationType.Trap, p, ELocationSource.ExplodedLocally);

            bool confirmedAdded = RecordConfirmations(territory, floor);
            if (changed || confirmedAdded)
                Database.Rebuild(territory, Confirmed, lastTrapThreshold, lastHoardThreshold);
            if (changed) Database.FlushIfDirty();
        }
        catch (Exception e)
        {
            ErrorOnce.Log(e, "[DeepDungeonLens] 陷阱與寶藏位置更新失敗");
        }
    }

    private void OnTerritoryChanged(ushort territory)
    {
        Database.FlushIfDirty();
        Confirmed.FlushIfDirty();
        downloadStarted.Remove(lastTerritory);
        lastTerritory = territory;
        visible = null;
        trapHook.TriggeredPositions.Clear();
        int cleared = stepped.Clear();
        if (cleared > 0 && Config.HideSteppedTraps)
            PluginLog.Information($"[DeepDungeonLens] 換區，恢復顯示因踩到陷阱而隱藏的陷阱標記（{cleared} 處觸發點）。");
    }

    private void MaybeStartDownload(ushort territory)
    {
        if ((PalantirMode)Config.PalantirMode != PalantirMode.OnlineDownloadOnly || downloadStarted.ContainsKey(territory))
            return;

        downloadStarted[territory] = true;
        if (Downloader.ShouldSkipAutomaticAttempt())
        {
            PluginLog.Debug($"[DeepDungeonLens] Palantir 仍在退避期（到 {Downloader.Status.RetryAfterUtc?.ToLocalTime():HH:mm}），區域 {territory} 只用本機資料。");
            return;
        }

        Downloader.Start(territory, PalantirAccount.Read(Config));
    }

    private void DrainDownloads()
    {
        while (Downloader.TryDequeue(out var r))
        {
            if (r.ChatNotice != null)
                DeepDungeonUtil.PrintChatMessage(r.ChatNotice);

            if (r.NewAccountId is { } account)
            {
                PalantirAccount.Write(Config, account);
                Config.Save();
                PluginLog.Information($"[DeepDungeonLens] Palantir 匿名帳號 {PalantirAccount.Partial(account)} 已存入設定（{(r.AccountReplaced ? "伺服器換發了新帳號" : "第一次建立")}；只用來下載）。");
            }

            if (!r.Success || (PalantirMode)Config.PalantirMode != PalantirMode.OnlineDownloadOnly) continue;

            var (count, matched) = Database.ApplyDownload(r.Territory, r.Locations);
            Database.Rebuild(r.Territory, Confirmed, lastTrapThreshold, lastHoardThreshold);
            Database.FlushIfDirty();
            var snap = Database.GetSnapshot(r.Territory);
            PluginLog.Information($"[DeepDungeonLens] 區域 {r.Territory} 套用下載：新增下載點 {count}、與本機點相同 {matched}；"
                                  + $"達回報門檻後顯示陷阱 {snap.Traps.Length}（門檻 {lastTrapThreshold}）、寶藏 {snap.Hoards.Length}（門檻 {lastHoardThreshold}）。");
        }
    }

    private void Scan()
    {
        visibleTraps.Clear();
        visibleHoards.Clear();
        triggered.Clear();

        int length = ObjectTable.Length;
        for (int i = EventObjectStartIndex; i < length; i++)
        {
            var obj = ObjectTable[i];
            if (obj == null) continue;

            // 已現形陷阱：2007182～2007186 死者宮殿、2009504 天之御柱、2013284 正統優雷卡（同 DataIds.TrapIDs）。
            switch (obj.BaseId)
            {
                case 2007182:
                case 2007183:
                case 2007184:
                case 2007185:
                case 2007186:
                case 2009504:
                case 2013284:
                    visibleTraps.Add(obj.Position);
                    break;
                case DataIds.AccursedHoard:
                case DataIds.AccursedHoardCoffer:
                    visibleHoards.Add(obj.Position);
                    break;
            }
        }

        while (trapHook.TriggeredPositions.TryDequeue(out var position))
        {
            PluginLog.Information($"[DeepDungeonLens] 偵測到踩到陷阱（動作效果），位置 {position.X:F1},{position.Y:F1},{position.Z:F1}。");
            triggered.Add(position);
            if (stepped.Add(position, DungeonService.Ready ? DungeonService.FloorDetails.CurrentFloor : 0) && Config.HideSteppedTraps)
                PluginLog.Information($"[DeepDungeonLens] 本層隱藏該處 {SteppedTrapState.Radius:F0} 米內的陷阱標記。");
        }
    }

    private void CaptureVisible(ushort territory, int floor)
    {
        long now = Environment.TickCount64;
        var previous = visible;
        if (previous != null && previous.SameContent(territory, floor, visibleTraps, visibleHoards))
        {
            previous.Touch(now);
            return;
        }

        visible = new VisibleLocationSnapshot(territory, floor, visibleTraps.ToArray(), visibleHoards.ToArray(), now);
    }

    private (bool Sight, bool Intuition, bool HoardFound, bool Safety) FloorFlags()
    {
        var dungeon = DungeonService;
        if (!dungeon.Ready) return default;
        var d = dungeon.FloorDetails;
        return (d.HasFloorEffect(Pomander.Sight) || d.MapRevealed,
                d.HasFloorEffect(Pomander.Intuition) || d.HoardOnFloor != null,
                d.HoardFound,
                d.HasFloorEffect(Pomander.Safety) || d.TrapsRemoved);
    }

    private bool RecordConfirmations(ushort territory, int floor)
    {
        if (visibleTraps.Count + visibleHoards.Count + triggered.Count == 0) return false;
        var (sight, intuition, hoardFound, _) = FloorFlags();
        bool added = false;
        try
        {
            foreach (var p in visibleTraps)
                added |= Observe(territory, floor, EConfirmedKind.Trap, p, EObservationSource.ObjectTable, sight, intuition, hoardFound);
            foreach (var p in visibleHoards)
                added |= Observe(territory, floor, EConfirmedKind.Hoard, p, EObservationSource.ObjectTable, sight, intuition, hoardFound);
            foreach (var p in triggered)
                added |= Observe(territory, floor, EConfirmedKind.Trap, p, EObservationSource.ActionEffect, sight, intuition, hoardFound);
        }
        finally
        {
            if (added) Confirmed.FlushIfDirty();
        }

        return added;
    }

    private bool Observe(ushort territory, int floor, EConfirmedKind kind, Vector3 p, EObservationSource source,
        bool sight, bool intuition, bool hoardFound)
    {
        var method = ConfirmationRules.Classify(kind, source, sight, intuition, hoardFound);
        return Confirmed.Observe(territory, floor, kind, p, method) == EObserveResult.Added;
    }

    #region 疊加層

    /// <summary>
    /// 地面疊加層與深宮地圖共用：這一幀要畫的快照與兩類的隱藏判定（魔陶器、顯示開關）。閘門關回 false。
    /// <paramref name="steppedVersion"/> 在踩到陷阱或換層時改變（地圖快取用）。只在主執行緒呼叫。
    /// </summary>
    public bool TryGetMarkers(out TerritorySnapshot snap, out bool hideTraps, out bool hideHoards, out int steppedVersion)
    {
        snap = TerritorySnapshot.Empty;
        hideTraps = hideHoards = true;
        steppedVersion = Config.HideSteppedTraps ? stepped.Count : -1;
        if (!active) return false;

        snap = Database.GetSnapshot(lastTerritory);
        var (sight, intuition, hoardFound, safety) = FloorFlags();
        hideTraps = !Config.LocTrapShow || (Config.LocTrapOnlyVisibleAfterPomander &&
                                            ((safety && Config.HideTrapsOnSafety) || (sight && Config.HideTrapsOnSight)));
        hideHoards = !Config.LocHoardShow || (Config.LocHoardOnlyVisibleAfterPomander && Config.HideHoardOnIntuition &&
                                              (intuition || hoardFound));
        return !(hideTraps && hideHoards);
    }

    /// <summary>這個陷阱標記本層是否因踩過而隱藏。</summary>
    public bool IsSteppedHidden(Vector3 p) => Config.HideSteppedTraps && stepped.Count > 0 && stepped.Covers(p);

    /// <summary>把本層踩過的陷阱位置（X,Z）抄進 <paramref name="dst"/>（先清空）。</summary>
    public void CopyStepped(List<Vector2> dst) => stepped.CopyTo(dst);

    private void OnDraw()
    {
        if (!Config.ShowLocationMarkers) return;
        try
        {
            if (!TryGetMarkers(out var snap, out bool hideTraps, out bool hideHoards, out _)) return;

            var drawList = ImGui.GetBackgroundDrawList();
            float faint = Math.Clamp(Config.UnconfirmedMarkerAlpha, 0.05f, 1f);
            bool hideStepped = Config.HideSteppedTraps && stepped.Count > 0;
            if (!hideTraps)
            {
                DrawSet(drawList, snap.FaintTraps, Config.LocTrapColor, faint, Config.LocTrapFill, hideStepped);
                DrawSet(drawList, snap.SolidTraps, Config.LocTrapColor, 1f, Config.LocTrapFill, hideStepped);
            }

            if (!hideHoards)
            {
                DrawSet(drawList, snap.FaintHoards, Config.LocHoardColor, faint, Config.LocHoardFill, false);
                DrawSet(drawList, snap.SolidHoards, Config.LocHoardColor, 1f, Config.LocHoardFill, false);
            }
        }
        catch (Exception e)
        {
            ErrorOnce.Log(e, "[DeepDungeonLens] 陷阱與寶藏標記繪製失敗");
        }
    }

    private void DrawSet(ImDrawListPtr drawList, Vector3[] points, uint color, float alpha, bool fill, bool skipStepped)
    {
        if (points.Length == 0 || color >> 24 == 0) return;
        uint stroke = ConfirmationRules.ScaleAlpha(color, alpha);
        uint fillColor = ConfirmationRules.ScaleAlpha((color & 0x00FFFFFF) | ((uint)MathF.Round(FillAlpha * 255) << 24), alpha);
        foreach (var p in points)
        {
            if (skipStepped && stepped.Covers(p)) continue;
            if (!GameGui.WorldToScreen(p, out _)) continue;
            if (!ProjectCircle(p)) continue;

            foreach (var v in circle) drawList.PathLineTo(v);
            if (fill) drawList.PathFillConvex(fillColor);
            foreach (var v in circle) drawList.PathLineTo(v);
            drawList.PathStroke(stroke, ImDrawFlags.Closed, ESPUtils.DefaultCircleThickness);
        }
    }

    /// <summary>地面圓投影到螢幕；任一點在鏡頭後方就整個不畫（避免拉出橫跨畫面的線）。</summary>
    private bool ProjectCircle(Vector3 center)
    {
        for (int i = 0; i < MarkerSegments; i++)
        {
            float a = i * (2 * MathF.PI / MarkerSegments);
            var world = new Vector3(center.X + MarkerRadius * MathF.Sin(a), center.Y, center.Z + MarkerRadius * MathF.Cos(a));
            if (!GameGui.WorldToScreen(world, out circle[i], out _))
                return false;
        }

        return true;
    }

    #endregion
}
