// 資料取法改寫自 BossmodReborn（BSD-3-Clause，Copyright (c) 2022-2024, Andrew Gilewsky）
// Modules/Global/DeepDungeon/AutoClear.cs 與 MinimapLayers.cs；BMR 從 WorldState 與封包事件取，這裡改成每幀直接讀
// InstanceContentDeepDungeon 與 ObjectTable。原授權全文見 THIRD-PARTY-NOTICES.md。
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using DeepDungeonLens.Model;
using DeepDungeonLens.Service;
using DeepDungeonLens.util;
using Treasure = FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using static FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.InstanceContentDeepDungeon;

namespace DeepDungeonLens.Radar;

/// <summary>
/// DD-13 深宮地圖的資料端：每幀在框架執行緒把遊戲狀態抄成受管理的快照，繪製端（同一條主執行緒）只讀快照。
/// </summary>
/// <remarks>
/// 不存任何原生指標或物件表包裝：物件只在當幀的迴圈裡讀，跨幀只留 EntityId 與純量。
/// 不 hook、不送封包、不寫遊戲記憶體。功能關閉時整個 Update 立刻返回。
/// </remarks>
public sealed unsafe class RadarService : IDisposable
{
    private const int Slots = Minimap.ChestTypeSlots;
    private const int TrailCapacity = 2048;
    private const float TrailSpacing = 2f;
    private const float TrailBreakDistance = 12f;

    /// <summary>開箱者判定距離（碼，中心到中心）：伸手開箱約 3 碼。</summary>
    private const float ChestOpenerRange = 6f;

    /// <summary>視覺怪近距加寬扇形的半徑（碼，不含怪的 hitbox）；與 BMR 繞怪的預設相同。</summary>
    private const float SightNearRadius = 8f;

    /// <summary>這一幀有資料可畫（在深宮、不是頭目層、功能開著）。</summary>
    public bool Active { get; private set; }

    public readonly RoomFlags[] Rooms = new RoomFlags[RoomCoords.NumRooms];
    public int PlayerRoom { get; private set; } = -1;
    public float PlayerRotation { get; private set; }
    public bool PassageActive { get; private set; }
    public bool ReturnActive { get; private set; }
    public readonly RoomCoords Coords = new();

    /// <summary>本層每格每型別「最多同時看過幾個」（取大值：遊戲的當幀清單會隨走動縮短甚至清空）。</summary>
    public readonly int[] ChestSeen = new int[RoomCoords.NumRooms * Slots];

    /// <summary>本層每格每型別開過幾個。開過的箱沒能歸格時不扣：殘留一個開過的標記可以接受，該有的箱消失不行。</summary>
    public readonly int[] ChestOpened = new int[RoomCoords.NumRooms * Slots];

    /// <summary>null＝座標閘門沒過（整層退回「地圖上有、位置不明」）。</summary>
    public List<ChestSpot>? ChestSpots { get; private set; }
    public List<HoardSpot>? HoardSpots { get; private set; }

    /// <summary>偵測到幾個埋藏寶藏實體（含放不上地圖的）。</summary>
    public int HoardDetected { get; private set; }

    /// <summary>每格目前偵測到幾隻敵人；null＝放不上地圖。0 的意思是「偵測不到」，不是「清空了」。</summary>
    public int[]? RoomEnemies { get; private set; }

    public readonly MinimapOverlay Overlay = new(TrailCapacity);

    /// <summary>雷達的地形貼圖（世界座標視圖）。</summary>
    public readonly RadarTerrain Terrain = new();

    /// <summary>本層走過的路（世界座標）；繪製端只讀。</summary>
    public TrailRecorder Trail => trail;

    /// <summary>陷阱與寶藏位置庫（DD-06）放得上這一層房間的點；null＝不畫（座標閘門沒過、功能關或 PalacePal 在線）。</summary>
    public List<LocationSpot>? LocationSpots { get; private set; }

    private readonly List<LocationSpot> locationSpots = [];
    private (object? Snap, int CoordsVersion, bool HideTraps, bool HideHoards, int Stepped) locationKey;

    private readonly List<ChestSpot> chestSpots = [];
    private readonly List<HoardSpot> hoardSpots = [];
    private readonly int[] roomEnemies = new int[RoomCoords.NumRooms];
    private readonly int[] chestLive = new int[RoomCoords.NumRooms * Slots];
    private readonly TrailRecorder trail = new(TrailCapacity, TrailSpacing, TrailBreakDistance);
    private readonly Dictionary<uint, TrackedChest> trackedChests = new();
    private readonly List<uint> goneChests = [];
    private readonly Dictionary<uint, string> mobNames = new();
    private (byte Dungeon, byte Floor) floorKey;
    private int trailConverted, trailConvertedVersion = -1, trailCoordsVersion = -1;
    private uint frame;

    private record struct TrackedChest(int Slot, int Room, int OpenerRoom, bool OpenerNear, uint SeenFrame);

    public void Start() => Framework.Update += OnUpdate;

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
        Terrain.Unload();
    }

    private void OnUpdate(IFramework framework)
    {
        try
        {
            Update();
        }
        catch (Exception e)
        {
            Active = false;
            ErrorOnce.Log(e, "更新深宮地圖資料時發生例外");
        }
    }

    private void Update()
    {
        Active = false;
        if (!Config.EnableRadar)
        {
            Terrain.Unload();
            return;
        }
        var dd = DeepDungeonService.GetDeepDungeon();
        if (dd == null || dd->DeepDungeonId == 0)
        {
            // 離開深宮就清空，重進同一層時才不會沿用上一趟的資料。
            if (floorKey != default)
            {
                floorKey = default;
                ResetFloor();
                Terrain.Unload();
            }
            return;
        }
        var player = ObjectTable.LocalPlayer;
        if (player == null)
            return;

        var dungeon = dd->DeepDungeonId;
        var floor = dd->Floor;
        if ((dungeon, floor) != floorKey)
        {
            floorKey = (dungeon, floor);
            ResetFloor();
        }
        if (floor == 0 || floor % 10 == 0 || (dungeon == 4 && floor == 99))
            return;

        var mapData = dd->MapData;
        for (var i = 0; i < RoomCoords.NumRooms; ++i)
            Rooms[i] = mapData[i];
        PassageActive = dd->PassageProgress >= 11;
        ReturnActive = dd->ReturnProgress >= 11;

        // 本人不保證在隊伍名單 0 號槽，要比 EntityId。
        var playerId = player.EntityId;
        PlayerRoom = -1;
        foreach (ref readonly var p in dd->Party)
        {
            if (p.EntityId == playerId)
            {
                PlayerRoom = p.RoomIndex is >= 0 and < RoomCoords.NumRooms ? p.RoomIndex : -1;
                break;
            }
        }

        // 房號 0 是合法房號；空槽是 ChestType 0。
        Array.Clear(chestLive);
        foreach (ref readonly var c in dd->Chests)
        {
            if (c.ChestType > 0 && c.RoomIndex is >= 0 and < RoomCoords.NumRooms)
                ++chestLive[c.RoomIndex * Slots + Minimap.ChestSlot(c.ChestType)];
        }
        for (var i = 0; i < ChestSeen.Length; ++i)
            ChestSeen[i] = Math.Max(ChestSeen[i], chestLive[i]);

        var pos = new Vector2(player.Position.X, player.Position.Z);
        PlayerRotation = player.Rotation;
        Coords.Update(dungeon, floor, dd->ActiveLayoutIndex, Rooms, PlayerRoom, pos, Environment.TickCount64);
        var coordsOk = Coords.State == RoomCoordState.Ok;

        var o = Overlay;
        o.Valid = coordsOk;
        o.Mobs.Clear();
        o.PlayerWorld = pos;
        o.PlayerPlaced = coordsOk && Coords.TryPlace(pos, Minimap.CellHalfPixels, out o.PlayerRoom, out o.PlayerOffset, out _);
        trail.Observe(pos.X, pos.Y);
        if (coordsOk && Config.MinimapRadar)
            Terrain.Update(ClientState.TerritoryType, dungeon, floor, player.Position, Coords, Rooms, trail, Config.MinimapRadarSeenOnly);
        else
            Terrain.Skip();
        LocationsSvc?.CopyStepped(o.SpentTraps);

        ScanObjects(dd, player.GameObjectId, coordsOk);

        ChestSpots = coordsOk ? chestSpots : null;
        HoardSpots = coordsOk && Config.MinimapShowHoard ? hoardSpots : null;
        RoomEnemies = coordsOk && Config.MinimapShowRoomEnemies ? roomEnemies : null;
        LocationSpots = coordsOk && Config.MinimapShowLocations ? BuildLocationSpots() : null;
        if (coordsOk && Config.MinimapExploredTrail)
            SyncTrail();
        Active = true;
    }

    /// <summary>位置庫的點只在快照、房間座標、隱藏判定或踩過的陷阱變了時重算；離所有房間都太遠的點不畫。</summary>
    private List<LocationSpot>? BuildLocationSpots()
    {
        var svc = LocationsSvc;
        if (svc == null || !svc.TryGetMarkers(out var snap, out var hideTraps, out var hideHoards, out var stepped))
        {
            locationKey = default;
            return null;
        }

        var key = ((object?)snap, Coords.Version, hideTraps, hideHoards, stepped);
        if (key == locationKey)
            return locationSpots;
        locationKey = key;
        locationSpots.Clear();
        const float limit = Minimap.CellHalfPixels - 4f;
        if (!hideTraps)
        {
            AddLocationSpots(svc, snap.FaintTraps, true, false, limit);
            AddLocationSpots(svc, snap.SolidTraps, true, true, limit);
        }
        if (!hideHoards)
        {
            AddLocationSpots(svc, snap.FaintHoards, false, false, limit);
            AddLocationSpots(svc, snap.SolidHoards, false, true, limit);
        }
        return locationSpots;
    }

    private void AddLocationSpots(Locations.LocationService svc, Vector3[] points, bool trap, bool confirmed, float limit)
    {
        foreach (var p in points)
        {
            if (trap && svc.IsSteppedHidden(p))
                continue;
            var world = new Vector2(p.X, p.Z);
            if (Coords.TryPlace(world, limit, out var room, out var off, out var clamped))
                locationSpots.Add(new LocationSpot(room, off, clamped, trap, confirmed, world));
        }
    }

    private void ScanObjects(InstanceContentDeepDungeon* dd, ulong playerObjectId, bool coordsOk)
    {
        ++frame;
        chestSpots.Clear();
        hoardSpots.Clear();
        Array.Clear(roomEnemies);
        HoardDetected = 0;
        var hoardFound = DungeonService.FloorDetails.HoardFound;
        const float spotLimit = Minimap.CellHalfPixels - 11f;
        const float mobLimit = Minimap.CellHalfPixels - 2f;

        foreach (var obj in ObjectTable)
        {
            var baseId = obj.BaseId;
            var world = new Vector2(obj.Position.X, obj.Position.Z);

            var slot = ChestSlotOf(obj, baseId);
            if (slot >= 0)
            {
                if (!obj.IsTargetable || (slot == 0 && IsTreasureOpened(obj)))
                    continue;
                var room = -1;
                if (coordsOk && Coords.TryPlace(world, spotLimit, out var r, out var off, out _))
                {
                    room = r;
                    chestSpots.Add(new ChestSpot(r, slot, off, world));
                }
                var openerRoom = FindOpener(dd, world, out var openerNear);
                trackedChests[obj.EntityId] = new TrackedChest(slot, room, openerRoom, openerNear, frame);
                continue;
            }

            if (baseId is DataIds.AccursedHoard or DataIds.AccursedHoardCoffer)
            {
                if (hoardFound)
                    continue;
                ++HoardDetected;
                if (coordsOk && Coords.TryPlace(world, spotLimit, out var hr, out var hoff, out _))
                    hoardSpots.Add(new HoardSpot(hr, hoff, baseId == DataIds.AccursedHoardCoffer ? HoardKind.Revealed : HoardKind.Buried, world));
                continue;
            }

            var isReturn = DataIds.ReturnIDs.Contains(baseId);
            if (isReturn || DataIds.PassageIDs.Contains(baseId))
            {
                RememberSpot(Overlay.Cairns, new RadarSpot(world, baseId, isReturn), 2f);
                continue;
            }
            if (DataIds.TrapIDs.ContainsKey(baseId))
            {
                RememberSpot(Overlay.Traps, new RadarSpot(world, baseId, false), 1f);
                continue;
            }

            if (!coordsOk || obj is not IBattleNpc npc || npc.BattleNpcKind != BattleNpcSubKind.Enemy || !obj.IsTargetable || obj.IsDead
                || DataIds.FriendlyIDs.Contains(baseId) || DataIds.FriendlyNameIds.Contains(npc.NameId))
                continue;
            var mobRoom = Coords.NearestRoom(world);
            if (mobRoom >= 0)
                ++roomEnemies[mobRoom];
            if (Config.MinimapShowMobs && Coords.TryPlace(world, mobLimit, out var mr, out var moff, out var clamped))
            {
                var engagement = obj.TargetObjectId == playerObjectId ? MobEngagement.TargetingYou
                    : ESPObject.ReadInCombat(obj) ? MobEngagement.InCombat
                    : MobEngagement.Idle;
                var aggro = AggroOf(npc.NameId);
                float detect = 0f, near = 0f;
                if (engagement == MobEngagement.Idle)
                {
                    var mimic = dd->DeepDungeonId == 1 && (DataIds.MimicIDs.Contains(baseId) || DataIds.MimicNameIds.Contains(npc.NameId));
                    detect = ESPObject.AggroDistance(obj.HitboxRadius, mimic);
                    if (aggro == ESPObject.ESPAggroType.Sight)
                        near = Math.Min(detect, obj.HitboxRadius + SightNearRadius);
                }
                Overlay.Mobs.Add(new MobSpot(mr, moff, clamped, aggro, engagement, obj.Rotation, MobName(npc), world, detect, near));
            }
        }

        // 上一幀還在、這一幀不見（或不可選取）的寶箱：當時有隊員在旁邊才算開掉，否則只是離開了載入範圍。
        goneChests.Clear();
        foreach (var (id, t) in trackedChests)
        {
            if (t.SeenFrame != frame)
                goneChests.Add(id);
        }
        foreach (var id in goneChests)
        {
            var t = trackedChests[id];
            trackedChests.Remove(id);
            if (!t.OpenerNear)
                continue;
            var room = MinimapGeometry.OpenedChestRoom(t.OpenerRoom, t.Room, out _);
            if (room >= 0)
                ++ChestOpened[room * Slots + t.Slot];
        }
    }

    private static void RememberSpot(List<RadarSpot> list, RadarSpot spot, float sameWithin)
    {
        foreach (var s in list)
        {
            if (s.BaseId == spot.BaseId && Vector2.DistanceSquared(s.World, spot.World) <= sameWithin * sameWithin)
                return;
        }
        if (list.Count < 64)
            list.Add(spot);
    }

    private static int ChestSlotOf(IGameObject obj, uint baseId)
        => obj.ObjectKind == ObjectKind.Treasure && DataIds.BronzeChestIDs.Contains(baseId) ? 0
         : baseId == DataIds.SilverChest ? 1
         : baseId == DataIds.GoldChest ? 2
         : -1;

    // 物件表本幀的位址、種類已確認是 Treasure 才讀。
    private static bool IsTreasureOpened(IGameObject obj)
        => obj.ObjectKind == ObjectKind.Treasure && obj.Address != 0
           && (((Treasure*)obj.Address)->Flags & Treasure.TreasureFlags.Opened) != 0;

    /// <summary>離 <paramref name="chest"/> 最近、在 <see cref="ChestOpenerRange"/> 內的深宮隊員的遊戲房號；沒有回 -1。</summary>
    private static int FindOpener(InstanceContentDeepDungeon* dd, Vector2 chest, out bool near)
    {
        near = false;
        var room = -1;
        var bestSq = ChestOpenerRange * ChestOpenerRange;
        foreach (ref readonly var p in dd->Party)
        {
            if (p.EntityId is 0 or 0xE0000000 || ObjectTable.SearchByEntityId(p.EntityId) is not { } member)
                continue;
            var dsq = Vector2.DistanceSquared(new Vector2(member.Position.X, member.Position.Z), chest);
            if (dsq <= bestSq)
            {
                bestSq = dsq;
                near = true;
                room = p.RoomIndex;
            }
        }
        return room;
    }

    private static ESPObject.ESPAggroType? AggroOf(uint nameId)
    {
        if (!MobService.MobInfoDictionary.TryGetValue(nameId, out var info))
            return null;
        if (DeepDungeonContentInfo.ContentMobInfoChanges.TryGetValue(DungeonService.CurrentContentId, out var overrides))
        {
            foreach (var m in overrides)
            {
                if (m.Id == nameId && m.AggroType != null)
                    return m.AggroType;
            }
        }
        return info.AggroType;
    }

    // 名字按 NameId 快取：每幀每隻怪都讀一次 SeString 會一直配置。
    private string MobName(IBattleNpc npc)
    {
        if (mobNames.TryGetValue(npc.NameId, out var name))
            return name;
        name = npc.Name.TextValue;
        if (name.Length > 0 && mobNames.Count < 512)
            mobNames[npc.NameId] = name;
        return name;
    }

    private void SyncTrail()
    {
        var o = Overlay;
        if (Coords.Version != trailCoordsVersion || trail.Version != trailConvertedVersion)
        {
            trailCoordsVersion = Coords.Version;
            trailConvertedVersion = trail.Version;
            trailConverted = 0;
            o.Fog.Clear();
        }

        var revealPx = Minimap.FogRevealYalms * MinimapGeometry.PixelsPerYalm;
        var n = Math.Min(trail.Count, o.TrailGrid.Length);
        for (var i = trailConverted; i < n; ++i)
        {
            o.TrailBreak[i] = trail.IsBreak(i);
            if (Coords.TryPlace(new Vector2(trail.X(i), trail.Z(i)), Minimap.CellHalfPixels, out var room, out var off, out _))
            {
                var g = MinimapGeometry.GridPoint(room, off);
                o.TrailGrid[i] = g;
                o.Fog.Reveal(g, revealPx);
            }
            else
            {
                o.TrailGrid[i] = new Vector2(float.NaN);
            }
        }
        trailConverted = n;
        o.TrailCount = n;
    }

    private void ResetFloor()
    {
        Array.Clear(ChestSeen);
        Array.Clear(ChestOpened);
        Terrain.Release(trail);
        Overlay.Cairns.Clear();
        Overlay.Traps.Clear();
        trackedChests.Clear();
        trail.Clear();
        Overlay.Fog.Clear();
        Overlay.TrailCount = 0;
        trailConverted = 0;
        trailConvertedVersion = -1;
        Coords.Reset();
    }
}
