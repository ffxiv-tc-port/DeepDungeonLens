// 改寫自 BossmodReborn（BSD-3-Clause，Copyright (c) 2022-2024, Andrew Gilewsky）
// Modules/Global/DeepDungeon/Minimap.cs；有修改（資料改由 RadarService 從遊戲狀態取得、拿掉點房間設目的地、
// 加畫陷阱與寶藏位置庫）。原授權全文見 THIRD-PARTY-NOTICES.md。
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using DeepDungeonLens.Model;
using DeepDungeonLens.util;
using static DeepDungeonLens.Model.ESPObject;
using static FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.InstanceContentDeepDungeon;

namespace DeepDungeonLens.Radar;

/// <summary>在物件表看到實體、而且放得上格子的寶箱。CellOffset 相對格子中心（像素），已夾在格內；World 是世界座標（X,Z），給雷達的地形視圖用。</summary>
public readonly record struct ChestSpot(int Room, int Slot, Vector2 CellOffset, Vector2 World);

/// <summary>兩態都來自遊戲自己放的事件物件：還埋著（空心）、已現形（實心）。不用任何位置資料庫去猜。</summary>
public enum HoardKind
{
    Buried,
    Revealed
}

public readonly record struct HoardSpot(int Room, Vector2 CellOffset, HoardKind Kind, Vector2 World);

/// <summary>陷阱與寶藏位置庫的一點。Confirmed＝我方確認（實色），否則可能位置（淡色）；Clamped＝在所屬房間的格子外，只有地形視圖畫。</summary>
public readonly record struct LocationSpot(int Room, Vector2 CellOffset, bool Clamped, bool Trap, bool Confirmed, Vector2 World);

/// <summary>換層前都記住的世界座標點：石塚（<see cref="IsReturn"/>＝再生）或現形的陷阱。</summary>
public readonly record struct RadarSpot(Vector2 World, uint BaseId, bool IsReturn);

public enum MobEngagement : byte
{
    Idle,
    InCombat,
    TargetingYou,
}

/// <summary>Aggro 為 null＝資料表查不到；Approximate＝實際位置超出格子、被夾到邊上。</summary>
/// <param name="DetectRadius">感知範圍半徑（碼，含 hitbox）；0＝已進戰鬥、不畫。視覺怪是面向扇形，其餘是圓。</param>
/// <param name="NearRadius">視覺怪近距加寬扇形的半徑（含 hitbox）；0＝不加寬。</param>
public readonly record struct MobSpot(int Room, Vector2 CellOffset, bool Approximate, ESPAggroType? Aggro, MobEngagement Engagement, float FacingRad, string Name, Vector2 World, float DetectRadius, float NearRadius);

/// <summary>精細圖層；<see cref="Valid"/> 為假＝本層座標閘門沒過，下面全部不可用。</summary>
public sealed class MinimapOverlay(int trailCapacity)
{
    public bool Valid;
    public bool PlayerPlaced;
    public int PlayerRoom;
    public Vector2 PlayerOffset;
    public readonly List<MobSpot> Mobs = [];

    /// <summary>走過的路的網格像素；放不上地圖的點是 NaN（繪製端當斷點）。</summary>
    public readonly Vector2[] TrailGrid = new Vector2[trailCapacity];
    public readonly bool[] TrailBreak = new bool[trailCapacity];
    public int TrailCount;
    public readonly FogGrid Fog = new();

    public Vector2 PlayerWorld;
    public readonly List<RadarSpot> Cairns = [];
    public readonly List<RadarSpot> Traps = [];

    /// <summary>本層踩過的陷阱，每幀照抄。</summary>
    public readonly List<Vector2> SpentTraps = [];
}

/// <summary>深宮地圖的繪製端：只讀 <see cref="RadarService"/> 當幀的快照，不碰遊戲記憶體。只在繪製執行緒用。</summary>
public sealed class Minimap(RadarService Data, Configuration Config)
{
    enum IconID : uint
    {
        ReturnClosed = 60905,
        ReturnOpen = 60906,
        PassageClosed = 60907,
        PassageOpen = 60908,
        ChestBronze = 60911,
        ChestSilver = 60912,
        ChestGold = 60913,
    }

    public const int ChestTypeSlots = 4;

    public const float CellPixels = MinimapGeometry.CellPixels;

    public const float CellHalfPixels = MinimapGeometry.CellHalfPixels;

    private const float SpotIconSize = 18f;

    public const int UnknownChestSlot = 3;

    // ABGR。NecroLens 風格基準：有外框、不疊顏色；灰＝不知道（不用警示色，這不是錯誤）。
    private const uint ColorConfirmedOutline = 0xFFFFFFFFu;
    private const uint ColorUnknown = 0xFFB4B4B4u;
    private const uint ColorCount = 0xFFFFFFFFu;
    private const uint ColorCountShadow = 0xFF000000u;
    private const uint ColorHoard = 0xFFF0E030u;

    private const float HoardMarkerRadius = 7f;
    private const float LocationMarkerRadius = 3.5f;

    // 敵人數只畫字、不疊底色：通道石沒開＝淡紅（找剩怪最有用），開了＝灰。
    private const uint ColorEnemyCount = 0xFF6E6EFFu;
    private const uint ColorEnemyCountDim = 0xFF9A9A9Au;

    private const uint ColorMobSight = 0xFF2E8CFFu;
    private const uint ColorMobProximity = 0xFF3C3CE8u;
    private const uint ColorMobSound = 0xFFFF3CFFu;
    private const uint ColorMobRing = 0xFFFFFFFFu;
    private const uint ColorShadow = 0xC0000000u;
    private const uint ColorTrail = 0xFF90E090u;
    private const uint ColorFog = 0x2CFFFFFFu;
    private const uint ColorRadarBackground = 0xFF141414u;
    private const uint ColorRadarBorder = 0xFF6E6E6Eu;

    private const uint ColorPlayerFill = 0xCCFFE6A0u;
    private const uint ColorPlayerOutline = 0xFFFFFFFFu;
    private const uint ColorPlayerRim = 0xD0000000u;
    private const uint ColorPlayerDot = 0xFF301010u;

    // 未啟用的石塚只加淺藍邊線＋深色外暈，已啟用的發光圖不加圈，兩態一眼分得出。
    private const uint ColorCairnClosedRing = 0xE6F0D2AAu;
    private const uint ColorCairnClosedHalo = 0xC0000000u;

    /// <summary>位置不確定的房間層級標示（還沒在物件表看過的石塚）的淡色。</summary>
    private const uint ColorRoomLevelFaint = 0x73FFFFFFu;

    private const float MobRadius = 4f;
    private const float TrapMarkerRadius = 5f, CairnIconSize = 24f;

    /// <summary>視覺怪的扇形半角，與近距加寬的半角。</summary>
    private const float SightHalfAngle = MathF.PI / 4f, SightNearHalfAngle = MathF.PI / 3f;

    /// <summary>「看過的範圍」以走過的路為中心往外亮多遠（碼）。</summary>
    public const float FogRevealYalms = 10f;

    /// <summary>遊戲的 ChestType 1／2／3＝銅／銀／金（沿用上游的假設）；其餘值進未知槽、畫成問號，不靜默丟掉。</summary>
    public static int ChestSlot(int type) => type >= 1 && type <= 3 ? type - 1 : UnknownChestSlot;

    private readonly int[] chestCounts = new int[RoomCoords.NumRooms * ChestTypeSlots];
    private readonly int[] located = new int[RoomCoords.NumRooms * ChestTypeSlots];
    private readonly int[] opened = new int[RoomCoords.NumRooms * ChestTypeSlots];

    private RoomFlags[] Rooms => Data.Rooms;
    private IReadOnlyList<ChestSpot>? ChestSpots => Data.ChestSpots;
    private IReadOnlyList<HoardSpot>? HoardSpots => Data.HoardSpots;
    private IReadOnlyList<int>? RoomEnemies => Data.RoomEnemies;

    public void Draw()
    {
        // 用計數不用位元 OR（同房兩個銅寶箱要畫兩個）；用本層累積值，因為遊戲的當幀清單會縮。
        for (var i = 0; i < chestCounts.Length; ++i)
        {
            opened[i] = Math.Min(Data.ChestOpened[i], Data.ChestSeen[i]);
            chestCounts[i] = MinimapGeometry.ChestsNotOpened(Data.ChestSeen[i], Data.ChestOpened[i]);
        }

        Array.Clear(located);
        if (ChestSpots != null)
        {
            foreach (var s in ChestSpots)
            {
                if ((uint)s.Room < RoomCoords.NumRooms && (uint)s.Slot < ChestTypeSlots)
                    ++located[s.Room * ChestTypeSlots + s.Slot];
            }
        }

        var playerCell = Data.PlayerRoom;

        using var _ = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2());

        var roomsTex = TextureProvider.GetFromGame("ui/uld/DeepDungeonNaviMap_Rooms_hr1.tex").GetWrapOrEmpty();
        var mapTex = TextureProvider.GetFromGame("ui/uld/DeepDungeonNaviMap_hr1.tex").GetWrapOrEmpty();
        var passageTex = TextureProvider.GetFromGameIcon(new((uint)(Data.PassageActive ? IconID.PassageOpen : IconID.PassageClosed))).GetWrapOrEmpty();
        var returnTex = TextureProvider.GetFromGameIcon(new((uint)(Data.ReturnActive ? IconID.ReturnOpen : IconID.ReturnClosed))).GetWrapOrEmpty();
        var bronzeTex = TextureProvider.GetFromGameIcon(new((uint)IconID.ChestBronze)).GetWrapOrEmpty();
        var silverTex = TextureProvider.GetFromGameIcon(new((uint)IconID.ChestSilver)).GetWrapOrEmpty();
        var goldTex = TextureProvider.GetFromGameIcon(new((uint)IconID.ChestGold)).GetWrapOrEmpty();

        var overlay = Data.Overlay is { Valid: true } o ? o : null;
        var playerPlaced = overlay is { PlayerPlaced: true };
        var playerGrid = playerPlaced ? MinimapGeometry.GridPoint(overlay!.PlayerRoom, overlay.PlayerOffset) : default;
        var radar = Config.MinimapRadar && playerPlaced;
        var terrain = Config.MinimapRadar && overlay != null && Data.Terrain is { Status: RadarTerrainStatus.Ready, Texture: not null };
        RadarUnavailable = Config.MinimapRadar && !playerPlaced && !terrain;
        TerrainFallback = radar && !terrain ? Data.Terrain.Status : RadarTerrainStatus.Off;
        var origin = ImGui.GetCursorScreenPos();
        var px = MinimapGeometry.PixelScale(ImGui.GetFontSize());
        View = terrain ? WorldView(origin, overlay!, px)
            : radar ? MinimapView.Radar(origin, playerGrid, Config.MinimapRadarRooms, px) : MinimapView.Whole(origin, px);

        var tex = new Textures(roomsTex, mapTex, passageTex, returnTex, bronzeTex, silverTex, goldTex, Data.PassageActive, Data.ReturnActive);
        if (terrain)
            DrawRadarWorld(tex, chestCounts, located, overlay!);
        else if (radar)
            DrawRadar(tex, chestCounts, located, playerCell, overlay!, playerGrid);
        else
            DrawWhole(tex, chestCounts, located, playerCell, overlay, playerPlaced && Config.MinimapPlayerPosition, playerGrid);
    }

    private MinimapView WorldView(Vector2 origin, MinimapOverlay overlay, float px)
    {
        if (Config.MinimapRadarView == RadarViewMode.WholeFloor)
        {
            Span<Vector2> centers = stackalloc Vector2[RoomCoords.NumRooms];
            ExistingCenters(centers);
            if (MinimapGeometry.FloorBounds(centers, MinimapGeometry.RoomYalms * 0.5f, out var min, out var max))
                return MinimapView.FloorWorld(origin, min, max, Config.MinimapRadarRooms, px);
        }
        return MinimapView.RadarWorld(origin, overlay.PlayerWorld, Config.MinimapRadarRooms, px);
    }

    // 本層存在的房間的中心；不存在的填 NaN。
    private void ExistingCenters(Span<Vector2> dst)
    {
        for (var i = 0; i < dst.Length; ++i)
            dst[i] = RoomExists(i) ? Data.Coords.Centers[i] : new Vector2(float.NaN);
    }

    private bool RoomExists(int room) => (byte)Rooms[room] != 0;

    public MinimapView View { get; private set; }

    /// <summary>雷達開著、但這一幀沒用地形畫的原因；<see cref="RadarTerrainStatus.Off"/>＝沒有退回。</summary>
    public RadarTerrainStatus TerrainFallback { get; private set; }

    /// <summary>設定開了雷達模式，但這一幀拿不到本人的格內位置，所以畫的是整張地圖。</summary>
    public bool RadarUnavailable { get; private set; }

    private readonly record struct Textures(
        Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap Rooms,
        Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap Map,
        Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap Passage,
        Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap Return,
        Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap Bronze,
        Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap Silver,
        Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap Gold,
        bool PassageActive,
        bool ReturnActive);

    private static (Vector2 Uv0, Vector2 Uv1) TileUv(int tile)
    {
        var xoff = 0.0104f + (tile & 3) * 0.25f;
        var yoff = 0.0104f + tile / 4 * 0.25f;
        return (new(xoff, yoff), new(xoff + 0.2292f, yoff + 0.2292f));
    }

    /// <summary>整張 5×5 地圖；精細圖層疊在房間底圖之上、標記之下。</summary>
    private void DrawWhole(in Textures tex, int[] chestCounts, int[] located, int playerCell, MinimapOverlay? overlay, bool precisePlayer, Vector2 playerGrid)
    {
        var dl = ImGui.GetWindowDrawList();
        var px = View.Scale;

        // 三層：0 房間底圖、1 看過的範圍與走過的路、2 其餘標記（逐格畫時不分層會被下一格的底圖蓋住）。
        dl.ChannelsSplit(3);
        try
        {
            for (var i = 0; i < 25; ++i)
            {
                using var _1 = new IdScope(i);

                var pos = ImGui.GetCursorPos();
                var tile = (byte)Rooms[i] & 0xF;
                var (uv0, uv1) = TileUv(tile);

                dl.ChannelsSetCurrent(0);
                ImGui.SetCursorPos(pos);
                ImGui.Image(tex.Rooms.Handle, new(CellPixels * px), uv0, uv1, tile > 0 ? new(1f) : new(0.6f));

                if (i == playerCell)
                {
                    ImGui.SetCursorPos(pos + new Vector2(12f * px));
                    ImGui.Image(tex.Map.Handle, new Vector2(64f * px), new Vector2(0.2424f, 0.4571f), new Vector2(0.4848f, 0.6857f));
                }
                dl.ChannelsSetCurrent(2);

                if (Rooms[i].HasFlag(RoomFlags.Passage))
                {
                    ImGui.SetCursorPos(pos + new Vector2(28f, 44f) * px);
                    DrawCairnIcon(dl, tex.Passage, tex.PassageActive, ImGui.GetCursorScreenPos(), 32f * px);
                }

                if (Rooms[i].HasFlag(RoomFlags.Return))
                {
                    ImGui.SetCursorPos(pos + new Vector2(28f, 44f) * px);
                    DrawCairnIcon(dl, tex.Return, tex.ReturnActive, ImGui.GetCursorScreenPos(), 32f * px);
                }

                ImGui.SetCursorPos(pos);
                var cellScreen = ImGui.GetCursorScreenPos();

                DrawChests(i, cellScreen, px, chestCounts, located, tex);
                DrawLocations(i, cellScreen, px);
                var hoardTooltip = DrawHoards(i, cellScreen, px);
                var enemies = DrawEnemyCount(i, cellScreen, px);

                if (i == playerCell && !precisePlayer)
                {
                    ImGui.SetCursorPos(pos + new Vector2(CellHalfPixels * px));
                    DrawPlayer(ImGui.GetCursorScreenPos(), Data.PlayerRotation, Config.MinimapPlayerMarkerScale * px);
                }

                ImGui.SetCursorPos(pos);
                ImGui.Dummy(new(CellPixels * px));
                if (ImGui.IsItemHovered())
                {
                    var tip = RoomTooltip(i, chestCounts, located, hoardTooltip, enemies, HoveredMobTooltip(overlay, ImGui.GetMousePos()));
                    if (tip != null)
                        ImGui.SetTooltip(tip);
                }
                if (i % 5 < 4)
                    ImGui.SameLine();
            }

            if (overlay != null)
            {
                dl.ChannelsSetCurrent(1);
                DrawFogAndTrail(dl, overlay);
                dl.ChannelsSetCurrent(2);
                DrawMobs(dl, overlay);
            }
            if (precisePlayer)
                DrawPlayer(View.ToScreen(playerGrid), Data.PlayerRotation, Config.MinimapPlayerMarkerScale * px);
        }
        finally
        {
            dl.ChannelsMerge();
        }
    }

    /// <summary>雷達模式：以本人為中心放大。全部用繪圖清單畫、只佔一個與整張地圖同大的項目，放大後超出的格子才不會撐大視窗。</summary>
    private void DrawRadar(in Textures tex, int[] chestCounts, int[] located, int playerCell, MinimapOverlay overlay, Vector2 playerGrid)
    {
        var view = View;
        ImGui.InvisibleButton("###ddradar", view.Size);
        var hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetMousePos();
        var hoveredRoom = hovered ? MinimapGeometry.RoomAtGridPoint(view.ToGrid(mouse)) : -1;

        var dl = ImGui.GetWindowDrawList();
        var min = view.Origin;
        var max = view.Origin + view.Size;
        var cell = CellPixels * view.Zoom;
        string? hoveredHoardTooltip = null;
        var hoveredEnemies = 0;

        dl.AddRectFilled(min, max, ColorRadarBackground);
        dl.PushClipRect(min, max, true);
        try
        {
            for (var i = 0; i < 25; ++i)
            {
                var cellScreen = view.ToScreen(new Vector2(i % 5 * CellPixels, i / 5 * CellPixels));
                var tile = (byte)Rooms[i] & 0xF;
                var (uv0, uv1) = TileUv(tile);
                dl.AddImage(tex.Rooms.Handle, cellScreen, cellScreen + new Vector2(cell), uv0, uv1, ImGui.GetColorU32(tile > 0 ? new Vector4(1f) : new Vector4(0.6f)));
                if (i == playerCell)
                    dl.AddImage(tex.Map.Handle, cellScreen + new Vector2(12f * view.Zoom), cellScreen + new Vector2(76f * view.Zoom), new Vector2(0.2424f, 0.4571f), new Vector2(0.4848f, 0.6857f));
            }

            DrawFogAndTrail(dl, overlay);

            for (var i = 0; i < 25; ++i)
            {
                var cellScreen = view.ToScreen(new Vector2(i % 5 * CellPixels, i / 5 * CellPixels));
                var iconAt = cellScreen + new Vector2(28f, 44f) * view.Zoom;
                if (Rooms[i].HasFlag(RoomFlags.Passage))
                    DrawCairnIcon(dl, tex.Passage, tex.PassageActive, iconAt, 32f * view.Zoom);
                if (Rooms[i].HasFlag(RoomFlags.Return))
                    DrawCairnIcon(dl, tex.Return, tex.ReturnActive, iconAt, 32f * view.Zoom);

                DrawChests(i, cellScreen, view.Zoom, chestCounts, located, tex);
                DrawLocations(i, cellScreen, view.Zoom);
                var hoardTooltip = DrawHoards(i, cellScreen, view.Zoom);
                var enemies = DrawEnemyCount(i, cellScreen, view.Zoom);
                if (i == hoveredRoom)
                {
                    hoveredHoardTooltip = hoardTooltip;
                    hoveredEnemies = enemies;
                }
            }

            DrawMobs(dl, overlay);
            DrawPlayer(view.ToScreen(playerGrid), Data.PlayerRotation, Config.MinimapPlayerMarkerScale * view.Scale);
        }
        finally
        {
            dl.PopClipRect();
        }
        dl.AddRect(min, max, ColorRadarBorder, 0f, ImDrawFlags.None, view.Scale);

        if (hoveredRoom >= 0)
        {
            var tip = RoomTooltip(hoveredRoom, chestCounts, located, hoveredHoardTooltip, hoveredEnemies, HoveredMobTooltip(overlay, mouse));
            if (tip != null)
                ImGui.SetTooltip(tip);
        }
    }

    /// <summary>雷達的地形視圖：真實的牆與通道，自己、怪、寶箱、寶藏、陷阱、石塚都畫在世界座標上。</summary>
    /// <remarks>房間層級的標示（還沒找到的寶箱、敵人數、沒看過的石塚）沒有世界座標，畫在以房間中心為中心、與整張地圖同大的一格虛擬框裡。</remarks>
    private void DrawRadarWorld(in Textures tex, int[] chestCounts, int[] located, MinimapOverlay overlay)
    {
        var view = View;
        ImGui.InvisibleButton("###ddradar", view.Size);
        Span<Vector2> centers = stackalloc Vector2[RoomCoords.NumRooms];
        ExistingCenters(centers);
        var mouse = ImGui.GetMousePos();
        var hoveredRoom = ImGui.IsItemHovered() ? MinimapGeometry.NearestRoomCenter(view.ToGrid(mouse), centers, Data.Coords.Tolerance) : -1;

        var dl = ImGui.GetWindowDrawList();
        var min = view.Origin;
        var max = view.Origin + view.Size;
        var px = view.Scale;
        var halfBox = new Vector2(CellHalfPixels * px);
        string? hoveredHoardTooltip = null;
        var hoveredEnemies = 0;

        dl.AddRectFilled(min, max, ColorRadarBackground);
        dl.PushClipRect(min, max, true);
        try
        {
            DrawTerrain(dl, Data.Terrain, view);
            if (Config.MinimapExploredTrail)
                DrawTrailWorld(dl, Data.Trail, view);
            if (Config.MinimapShowMobs && Config.MinimapRadarDetection)
                DrawDetectionRanges(dl, overlay, view);
            DrawTraps(dl, overlay, view);

            var passageSeen = false;
            var returnSeen = false;
            foreach (var s in overlay.Cairns)
            {
                returnSeen |= s.IsReturn;
                passageSeen |= !s.IsReturn;
            }

            // 石塚全部先畫完再畫寶箱：相鄰房間的框會重疊，同一圈迴圈裡畫會蓋住上一間的寶箱。
            for (var i = 0; i < centers.Length; ++i)
            {
                if (!float.IsFinite(centers[i].X))
                    continue;
                var iconAt = view.ToScreen(centers[i]) - halfBox + new Vector2(28f, 44f) * px;
                if (Rooms[i].HasFlag(RoomFlags.Passage) && !passageSeen)
                    DrawCairnIcon(dl, tex.Passage, tex.PassageActive, iconAt, 32f * px, ColorRoomLevelFaint);
                if (Rooms[i].HasFlag(RoomFlags.Return) && !returnSeen)
                    DrawCairnIcon(dl, tex.Return, tex.ReturnActive, iconAt, 32f * px, ColorRoomLevelFaint);
            }
            var cairn = CairnIconSize * px;
            foreach (var s in overlay.Cairns)
                DrawCairnIcon(dl, s.IsReturn ? tex.Return : tex.Passage, s.IsReturn ? tex.ReturnActive : tex.PassageActive, view.ToScreen(s.World) - new Vector2(cairn * 0.5f), cairn);

            for (var i = 0; i < centers.Length; ++i)
            {
                if (!float.IsFinite(centers[i].X))
                    continue;
                var cellScreen = view.ToScreen(centers[i]) - halfBox;
                DrawLocations(i, cellScreen, px);
                DrawChests(i, cellScreen, px, chestCounts, located, tex);
                var hoardTooltip = DrawHoards(i, cellScreen, px);
                var enemies = DrawEnemyCount(i, cellScreen, px);
                if (i == hoveredRoom)
                {
                    hoveredHoardTooltip = hoardTooltip;
                    hoveredEnemies = enemies;
                }
            }

            DrawMobs(dl, overlay);
            DrawPlayer(view.ToScreen(overlay.PlayerWorld), Data.PlayerRotation, Config.MinimapPlayerMarkerScale * px);
        }
        finally
        {
            dl.PopClipRect();
        }
        dl.AddRect(min, max, ColorRadarBorder, 0f, ImDrawFlags.None, px);

        if (hoveredRoom >= 0)
        {
            var tip = RoomTooltip(hoveredRoom, chestCounts, located, hoveredHoardTooltip, hoveredEnemies, HoveredMobTooltip(overlay, mouse));
            if (tip != null)
                ImGui.SetTooltip(tip);
        }
    }

    // 整張一次畫，或只畫看過的格子（每列連續的一段一次）。
    private static void DrawTerrain(ImDrawListPtr dl, RadarTerrain terrain, MinimapView view)
    {
        var handle = terrain.Texture!.Handle;
        var origin = terrain.Origin;
        var size = terrain.Size;
        if (terrain.Reveal is not { } mask)
        {
            dl.AddImage(handle, view.ToScreen(origin), view.ToScreen(origin + size));
            return;
        }

        var (x0, y0, x1, y1) = mask.CellRange(view.ToGrid(view.Origin), view.ToGrid(view.Origin + view.Size));
        for (var y = y0; y < y1; ++y)
        {
            var x = x0;
            while (mask.NextRun(y, ref x, x1, out var start, out var end))
            {
                var w0 = Vector2.Clamp(mask.Origin + new Vector2(start, y) * mask.CellYalms, origin, origin + size);
                var w1 = Vector2.Clamp(mask.Origin + new Vector2(end, y + 1) * mask.CellYalms, origin, origin + size);
                if (w1.X > w0.X && w1.Y > w0.Y)
                    dl.AddImage(handle, view.ToScreen(w0), view.ToScreen(w1), (w0 - origin) / size, (w1 - origin) / size);
            }
        }
    }

    private static void DrawTrailWorld(ImDrawListPtr dl, TrailRecorder trail, MinimapView view)
    {
        var n = trail.Count;
        if (_trailScreenScratch.Length < n)
            _trailScreenScratch = new Vector2[trail.Capacity];
        var pts = _trailScreenScratch;
        for (var i = 0; i < n; ++i)
            pts[i] = view.ToScreen(new Vector2(trail.X(i), trail.Z(i)));
        PolylineRuns(dl, pts, pts.AsSpan(0, n), trail.Breaks, view.Scale);
    }

    /// <summary>還沒發現你的怪的感知範圍：視覺＝面向扇形（近距加寬）、其餘＝圓；細外框＋很淡的填色。</summary>
    /// <remarks>近距加寬時外框畫成聯集的一條閉合路徑，填色拆成主扇形加兩側不重疊的窄扇形，重疊處才不會疊色。</remarks>
    private static void DrawDetectionRanges(ImDrawListPtr dl, MinimapOverlay overlay, MinimapView view)
    {
        var lo = view.ToGrid(view.Origin);
        var hi = view.ToGrid(view.Origin + view.Size);
        var thick = view.Scale;
        foreach (var m in overlay.Mobs)
        {
            var r = m.DetectRadius;
            if (!(r > 0f) || m.World.X + r < lo.X || m.World.X - r > hi.X || m.World.Y + r < lo.Y || m.World.Y - r > hi.Y)
                continue;
            var c = view.ToScreen(m.World);
            var rs = r * view.Zoom;
            var col = MobColor(m.Aggro) & 0x00FFFFFFu;
            var fill = col | 0x1E000000u;
            var line = col | 0xB4000000u;
            if (m.Aggro != ESPAggroType.Sight)
            {
                dl.AddCircleFilled(c, rs, fill, 24);
                dl.AddCircle(c, rs, line, 24, thick);
                continue;
            }

            var (a0, a1) = MinimapGeometry.ConeScreenArc(m.FacingRad, SightHalfAngle);
            var (w0, w1) = MinimapGeometry.ConeScreenArc(m.FacingRad, SightNearHalfAngle);
            var ns = m.NearRadius * view.Zoom;
            var widened = ns > 0f;
            dl.PathLineTo(c);
            dl.PathArcTo(c, rs, a0, a1, 12);
            dl.PathFillConvex(fill);
            if (widened)
            {
                dl.PathLineTo(c);
                dl.PathArcTo(c, ns, w0, a0, 4);
                dl.PathFillConvex(fill);
                dl.PathLineTo(c);
                dl.PathArcTo(c, ns, a1, w1, 4);
                dl.PathFillConvex(fill);
            }
            dl.PathLineTo(c);
            if (widened)
                dl.PathArcTo(c, ns, w0, a0, 4);
            dl.PathArcTo(c, rs, a0, a1, 12);
            if (widened)
                dl.PathArcTo(c, ns, a1, w1, 4);
            dl.PathStroke(line, ImDrawFlags.Closed, thick);
        }
    }

    // 現形的陷阱＝實心菱形（分色同疊加層）；踩過的＝灰色空心。
    private static void DrawTraps(ImDrawListPtr dl, MinimapOverlay overlay, MinimapView view)
    {
        var px = view.Scale;
        var r = TrapMarkerRadius * px;
        foreach (var t in overlay.SpentTraps)
            Diamond(dl, view.ToScreen(t), r, ColorUnknown, false, px);
        foreach (var t in overlay.Traps)
        {
            var spent = false;
            foreach (var s in overlay.SpentTraps)
                spent |= Vector2.DistanceSquared(s, t.World) <= 4f;
            if (!spent)
                Diamond(dl, view.ToScreen(t.World), r, DataIds.TrapColors.GetValueOrDefault(t.BaseId, 0xFF0000FFu), true, px);
        }
    }

    private static void Diamond(ImDrawListPtr dl, Vector2 c, float r, uint col, bool filled, float px)
    {
        var n = c - new Vector2(0, r);
        var e = c + new Vector2(r, 0);
        var s = c + new Vector2(0, r);
        var w = c - new Vector2(r, 0);
        if (filled)
            dl.AddQuadFilled(n, e, s, w, col);
        dl.AddQuad(n, e, s, w, ColorShadow, 2.5f * px);
        dl.AddQuad(n, e, s, w, filled ? 0xFF000000u : col, (filled ? 1f : 1.5f) * px);
    }

    private Vector2 SpotScreen(Vector2 cellScreen, float zoom, Vector2 cellOffset, Vector2 world)
        => View.IsWorld ? View.ToScreen(world) : cellScreen + (new Vector2(CellHalfPixels) + cellOffset) * zoom;

    private Vector2 MobScreen(in MobSpot m) => View.ToScreen(View.IsWorld ? m.World : MinimapGeometry.GridPoint(m.Room, m.CellOffset));

    private int DrawEnemyCount(int room, Vector2 cellScreen, float zoom)
    {
        var enemies = RoomEnemies != null && room < RoomEnemies.Count ? RoomEnemies[room] : 0;
        if (enemies <= 0)
            return 0;
        // 左下角：上排是寶箱、中間是玩家箭頭與寶箱點位、(28,44) 是通道石／回歸點，左下是唯一還空著的角落
        var px = View.Scale;
        var at = cellScreen + new Vector2(4f * px, CellPixels * zoom - 20f * px);
        // 通道石還沒開的時候找剩下的怪最有價值；開了之後淡化，避免全程視覺噪音
        var color = Data.PassageActive ? ColorEnemyCountDim : ColorEnemyCount;
        var dl = ImGui.GetWindowDrawList();
        dl.AddText(at + new Vector2(px), ColorCountShadow, $"x{enemies}");
        dl.AddText(at, color, $"x{enemies}");
        return enemies;
    }

    private string? RoomTooltip(int room, int[] chestCounts, int[] located, string? hoardTooltip, int enemies, string? mobTooltip)
    {
        var tip = ChestTooltip(room, chestCounts, located);
        if (hoardTooltip != null)
            tip = tip == null ? hoardTooltip : $"{tip}\n{hoardTooltip}";
        if (enemies > 0)
        {
            var line = string.Format("此處偵測到 {0} 隻敵人", enemies);
            tip = tip == null ? line : $"{line}\n{tip}";
        }
        if (mobTooltip != null)
            tip = tip == null ? mobTooltip : $"{mobTooltip}\n{tip}";
        return tip;
    }

    private void DrawFogAndTrail(ImDrawListPtr dl, MinimapOverlay overlay)
    {
        var view = View;
        if (Config.MinimapExploredTrail)
        {
            var fog = overlay.Fog;
            for (var sy = 0; sy < FogGrid.SubCount; ++sy)
            {
                var run = -1;
                for (var sx = 0; sx <= FogGrid.SubCount; ++sx)
                {
                    var on = sx < FogGrid.SubCount && fog.IsRevealed(sx, sy);
                    if (on && run < 0)
                    {
                        run = sx;
                    }
                    else if (!on && run >= 0)
                    {
                        dl.AddRectFilled(view.ToScreen(new Vector2(run * FogGrid.SubPixels, sy * FogGrid.SubPixels)),
                            view.ToScreen(new Vector2(sx * FogGrid.SubPixels, (sy + 1) * FogGrid.SubPixels)), ColorFog);
                        run = -1;
                    }
                }
            }

            DrawTrail(dl, overlay, view);
        }
    }

    // 換算到螢幕座標的暫存；只在主執行緒的繪製裡用
    private static Vector2[] _trailScreenScratch = [];

    private static void DrawTrail(ImDrawListPtr dl, MinimapOverlay overlay, MinimapView view)
    {
        var n = Math.Min(overlay.TrailCount, overlay.TrailGrid.Length);
        if (_trailScreenScratch.Length < n)
            _trailScreenScratch = new Vector2[overlay.TrailGrid.Length];
        var pts = _trailScreenScratch;
        var grid = overlay.TrailGrid.AsSpan(0, n);
        for (var i = 0; i < n; ++i)
            pts[i] = view.ToScreen(grid[i]);

        PolylineRuns(dl, pts, grid, overlay.TrailBreak.AsSpan(0, n), view.Scale);
    }

    private static void PolylineRuns(ImDrawListPtr dl, Vector2[] screen, ReadOnlySpan<Vector2> points, ReadOnlySpan<bool> breaks, float scale)
    {
        var from = 0;
        while (MinimapGeometry.NextTrailRun(points, breaks, ref from, out var start, out var count))
        {
            dl.AddPolyline(ref screen[start], count, ColorShadow, ImDrawFlags.None, 3f * scale);
            dl.AddPolyline(ref screen[start], count, ColorTrail, ImDrawFlags.None, 1.5f * scale);
        }
    }

    private void DrawMobs(ImDrawListPtr dl, MinimapOverlay overlay)
    {
        if (!Config.MinimapShowMobs)
            return;
        var view = View;
        var px = view.Scale;
        var r = MobRadius * px;
        var mobs = overlay.Mobs;
        var count = mobs.Count;
        for (var i = 0; i < count; ++i)
        {
            var m = mobs[i];
            var c = MobScreen(m);
            var col = MobColor(m.Aggro);
            // 位置超出格子＝只是大概（淡色）；在格子裡、或畫在世界座標上＝實際位置（實色）
            if (m.Approximate && !view.IsWorld)
                col = (col & 0x00FFFFFFu) | 0x70000000u;

            if (m.Aggro == ESPAggroType.Sight)
            {
                var tip = c + MinimapGeometry.FacingOnMap(m.FacingRad) * (r + 6f * px);
                dl.AddLine(c, tip, ColorShadow, 3.5f * px);
                dl.AddLine(c, tip, col, 1.6f * px);
            }
            dl.AddCircleFilled(c, r + 1.5f * px, ColorShadow);
            dl.AddCircleFilled(c, r, col);
            if (m.Engagement != MobEngagement.Idle)
            {
                var thick = (m.Engagement == MobEngagement.TargetingYou ? 2.4f : 1.2f) * px;
                dl.AddCircle(c, r + 3f * px, ColorShadow, 0, thick + 1.5f * px);
                dl.AddCircle(c, r + 3f * px, ColorMobRing, 0, thick);
            }
        }
    }

    private static void DrawCairnIcon(ImDrawListPtr dl, Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap icon, bool active, Vector2 min, float size, uint tint = 0xFFFFFFFFu)
    {
        if (!active)
        {
            var center = min + new Vector2(size * 0.5f);
            var r = size * 0.5f;
            var w = MathF.Max(1f, size / 16f);
            var alpha = (tint >> 24) / 255f;
            dl.AddCircle(center, r, ScaleAlpha(ColorCairnClosedHalo, alpha), 0, w * 2.2f);
            dl.AddCircle(center, r, ScaleAlpha(ColorCairnClosedRing, alpha), 0, w);
        }
        dl.AddImage(icon.Handle, min, min + new Vector2(size), default, Vector2.One, tint);
    }

    private static uint ScaleAlpha(uint abgr, float alpha) => ((uint)((abgr >> 24) * Math.Clamp(alpha, 0f, 1f)) << 24) | (abgr & 0x00FFFFFFu);

    private static uint MobColor(ESPAggroType? kind) => kind switch
    {
        ESPAggroType.Sight => ColorMobSight,
        ESPAggroType.Sound => ColorMobSound,
        ESPAggroType.Proximity => ColorMobProximity,
        _ => ColorUnknown,
    };

    private string? HoveredMobTooltip(MinimapOverlay? overlay, Vector2 mouse)
    {
        if (overlay == null || !Config.MinimapShowMobs)
            return null;
        var view = View;
        var best = -1;
        var hit = (MobRadius + 3f) * view.Scale;
        var bestSq = hit * hit;
        var mobs = overlay.Mobs;
        for (var i = 0; i < mobs.Count; ++i)
        {
            var d = MobScreen(mobs[i]) - mouse;
            var dsq = d.LengthSquared();
            if (dsq <= bestSq)
            {
                bestSq = dsq;
                best = i;
            }
        }
        if (best < 0)
            return null;

        var m = mobs[best];
        var aggro = m.Aggro switch
        {
            ESPAggroType.Sight => "視覺型（只看得到面前）",
            ESPAggroType.Sound => "聽覺型（你移動時會察覺）",
            ESPAggroType.Proximity => "接近型",
            _ => "偵測方式不明",
        };
        var state = m.Engagement switch
        {
            MobEngagement.TargetingYou => "戰鬥中，目標是你",
            MobEngagement.InCombat => "戰鬥中",
            _ => "還沒發現你",
        };
        var line = string.Format("{0}：{1}，{2}", m.Name.Length > 0 ? m.Name : "?", aggro, state);
        return m.Approximate && !view.IsWorld
            ? $"{line}\n{"在所屬房間的格子外，地圖上的位置只是大概。"}"
            : line;
    }

    private void DrawChests(int room, Vector2 cellScreen, float zoom, int[] chestCounts, int[] located, in Textures tex)
    {
        var dl = ImGui.GetWindowDrawList();
        var px = View.Scale;
        var icon = SpotIconSize * px;

        // ① 已找到實體位置的：直接畫在格子裡的真實點位上
        if (ChestSpots != null)
        {
            var lenS = ChestSpots.Count;
            for (var i = 0; i < lenS; ++i)
            {
                var s = ChestSpots[i];
                if (s.Room != room)
                    continue;

                var screen = SpotScreen(cellScreen, zoom, s.CellOffset, s.World) - new Vector2(icon * 0.5f);
                if (s.Slot == UnknownChestSlot)
                    dl.AddText(screen + new Vector2(icon * 0.25f, 0f), ColorUnknown, "?");
                else
                    dl.AddImage(SlotTexture(s.Slot, tex).Handle, screen, screen + new Vector2(icon));
                // NecroLens 風格：有外框、不疊顏色
                dl.AddRect(screen - new Vector2(px), screen + new Vector2(icon + px), ColorConfirmedOutline, 3f * px);
            }
        }

        // ② 地圖清單說有、但還沒找到實體的：上排摘要，半透明＋問號＋還沒找到的數量
        Span<(int Slot, int Total, int Located, int Remaining)> pending = stackalloc (int, int, int, int)[ChestTypeSlots];
        var count = 0;
        for (var s = 0; s < ChestTypeSlots; ++s)
        {
            var idx = room * ChestTypeSlots + s;
            var total = chestCounts[idx];
            var remaining = total - located[idx];
            if (remaining > 0)
                pending[count++] = (s, total, located[idx], remaining);
        }

        // 一格 88px。三種以內用 28px 一階（圖示 26px），出現未知型別而變成四種時縮到 21px 一階。
        var step = (count > 3 ? 21f : 28f) * px;
        var size = step - 2f * px;

        for (var e = 0; e < count; ++e)
        {
            var (slot, total, locatedCount, remaining) = pending[e];

            var screen = cellScreen + new Vector2(2f * px + e * step, 2f * px);

            if (slot == UnknownChestSlot)
            {
                // 沒有對應圖示的型別：畫框加問號。🔴 不要因為「不認得」就不畫。
                dl.AddRect(screen, screen + new Vector2(size), ColorUnknown, 3f * px);
                dl.AddText(screen + new Vector2(size * 0.28f, size * 0.1f), ColorUnknown, "?");
            }
            else
            {
                dl.AddImage(SlotTexture(slot, tex).Handle, screen, screen + new Vector2(size), default, new Vector2(1f),
                    ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.45f)));
            }

            // 🔴 位置不明的角標問號：這是「不知道」本身，一定要留在格子上，不能只寫進 tooltip
            dl.AddText(screen + new Vector2(size - 8f * px, -4f * px), ColorUnknown, "?");

            if (remaining > 1)
            {
                // 帶一格陰影，免得白字落在金寶箱圖示上看不見
                var at = screen + new Vector2(size - 9f * px, size - 16f * px);
                dl.AddText(at + new Vector2(px), ColorCountShadow, $"{remaining}");
                dl.AddText(at, ColorCount, $"{remaining}");
            }
        }
    }

    private string? ChestTooltip(int room, int[] chestCounts, int[] located)
    {
        List<string>? tips = null;
        for (var s = 0; s < ChestTypeSlots; ++s)
        {
            var n = opened[room * ChestTypeSlots + s];
            if (n > 0)
                (tips ??= []).Add(string.Format("{0} x{1}：已開啟", SlotName(s), n));
        }

        if (ChestSpots != null)
        {
            for (var s = 0; s < ChestTypeSlots; ++s)
            {
                var n = located[room * ChestTypeSlots + s];
                if (n > 0)
                    (tips ??= []).Add(string.Format("{0} x{1}：已找到位置", SlotName(s), n));
            }
        }

        for (var s = 0; s < ChestTypeSlots; ++s)
        {
            var idx = room * ChestTypeSlots + s;
            var total = chestCounts[idx];
            if (total - located[idx] <= 0)
                continue;
            (tips ??= []).Add(ChestSpots == null
                ? string.Format("{0} x{1}：地圖上有，但這一層無法顯示確切位置", SlotName(s), total)
                : string.Format("{0} x{1}：地圖上有，目前已找到 {2} 個", SlotName(s), total, located[idx]));
        }

        return tips == null ? null : string.Join("\n", tips);
    }

    private readonly struct IdScope : IDisposable
    {
        public IdScope(int id) => ImGui.PushID(id);
        public void Dispose() => ImGui.PopID();
    }

    // 位置庫的點：深色外框＋細圈，淡色＝可能位置、實色＝我方確認；顏色沿用地面標記的設定。
    private void DrawLocations(int room, Vector2 cellScreen, float zoom)
    {
        var spots = Data.LocationSpots;
        if (spots == null)
            return;

        var dl = ImGui.GetWindowDrawList();
        var r = LocationMarkerRadius * View.Scale;
        var faint = Math.Clamp(Config.UnconfirmedMarkerAlpha, 0.05f, 1f);
        foreach (var s in spots)
        {
            if (s.Room != room || (s.Clamped && !View.IsWorld))
                continue;
            var color = s.Trap ? Config.LocTrapColor : Config.LocHoardColor;
            var alpha = (s.Confirmed ? 1f : faint) * MathF.Max((color >> 24) / 255f, 0.5f);
            var center = SpotScreen(cellScreen, zoom, s.CellOffset, s.World);
            dl.AddCircle(center, r, ScaleAlpha(ColorCountShadow, alpha), 12, 2.6f * View.Scale);
            dl.AddCircle(center, r, ScaleAlpha(color | 0xFF000000u, alpha), 12, 1.3f * View.Scale);
        }
    }

    private string? DrawHoards(int room, Vector2 cellScreen, float zoom)
    {
        if (HoardSpots == null)
            return null;

        var dl = ImGui.GetWindowDrawList();
        var best = (HoardKind?)null;
        var count = HoardSpots.Count;

        for (var i = 0; i < count; ++i)
        {
            var s = HoardSpots[i];
            if (s.Room != room)
                continue;

            // 與 DrawChests 同一套換算
            var center = SpotScreen(cellScreen, zoom, s.CellOffset, s.World);

            var r = HoardMarkerRadius * View.Scale;

            // 菱形四角
            var top = new Vector2(center.X, center.Y - r);
            var right = new Vector2(center.X + r, center.Y);
            var bottom = new Vector2(center.X, center.Y + r);
            var left = new Vector2(center.X - r, center.Y);

            // NecroLens 風格：先深色外框再本體，不疊半透明色塊。
            dl.AddQuad(top, right, bottom, left, ColorCountShadow, 3f * View.Scale);
            if (s.Kind == HoardKind.Revealed)
                dl.AddQuadFilled(top, right, bottom, left, ColorHoard);
            else
                dl.AddQuad(top, right, bottom, left, ColorHoard, 1.6f * View.Scale);

            // 🔴 一格裡混著兩態時，tooltip 要講最有把握的那一個，不是第一個碰到的
            if (best == null || s.Kind > best)
                best = s.Kind;
        }

        return best switch
        {
            HoardKind.Revealed => "埋藏的寶藏：已經現形，可以直接取得",
            HoardKind.Buried => "埋藏的寶藏：埋在這裡（挖出來之前遊戲裡看不見）",
            _ => null,
        };
    }

    private static Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap SlotTexture(int slot, in Textures tex)
        => slot == 0 ? tex.Bronze : slot == 1 ? tex.Silver : tex.Gold;

    private static string SlotName(int slot) => slot switch
    {
        0 => "銅寶箱",
        1 => "銀寶箱",
        2 => "金寶箱",
        _ => "無法辨識類型的寶箱",
    };

    private static void DrawPlayer(Vector2 center, float rotation, float scale)
    {
        var fwd = Rotate(new(0f, -1f), -MathF.Cos(rotation), MathF.Sin(rotation));
        var angle = MathF.Atan2(fwd.Y, fwd.X);
        var dl = ImGui.GetWindowDrawList();
        var r = PlayerBodyRadius * scale;
        var tip = PlayerTipDistance * scale;
        var rim = MathF.Max(1f, 1.5f * scale);
        PathTeardrop(dl, center, angle, r + rim, tip + rim * tip / MathF.Sqrt(tip * tip - r * r));
        dl.PathFillConvex(ColorPlayerRim);
        PathTeardrop(dl, center, angle, r, tip);
        dl.PathFillConvex(ColorPlayerFill);
        PathTeardrop(dl, center, angle, r, tip);
        dl.PathStroke(ColorPlayerOutline, ImDrawFlags.Closed, MathF.Max(1f, 1.5f * scale));
        dl.AddCircleFilled(center, PlayerDotRadius * scale, ColorPlayerDot);
    }

    // 水滴外形照遊戲箭頭貼圖量的：圓身半徑 20、尖端離樞紐 32.5、中心點半徑 5（原尺寸像素），樞紐＝圓心＝本人位置
    private const float PlayerBodyRadius = 20f, PlayerTipDistance = 32.5f, PlayerDotRadius = 5f;

    private static void PathTeardrop(ImDrawListPtr dl, Vector2 center, float angle, float radius, float tip)
    {
        var half = MathF.Acos(radius / tip);
        dl.PathArcTo(center, radius, angle + half, angle + 2f * MathF.PI - half, 24);
        dl.PathLineTo(center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * tip);
    }

    private static Vector2 Rotate(Vector2 v, float cosA, float sinA) => new(v.X * cosA - v.Y * sinA, v.X * sinA + v.Y * cosA);
}
