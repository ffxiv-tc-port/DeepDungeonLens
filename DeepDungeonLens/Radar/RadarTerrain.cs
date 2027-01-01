// 改寫自 BossmodReborn（BSD-3-Clause，Copyright (c) 2022-2024, Andrew Gilewsky）
// Modules/Global/DeepDungeon/MinimapLayers.cs 的「雷達地形」與 AutoClear.cs 的封口輸入；有修改
// （障礙圖改從插件內嵌的 terrain.zip 讀、不共用尋路的障礙圖）。原授權全文見 THIRD-PARTY-NOTICES.md。
using System;
using System.Buffers;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using RoomFlags = FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.InstanceContentDeepDungeon.RoomFlags;

namespace DeepDungeonLens.Radar;

/// <summary>雷達地形視圖的取景。存進設定檔，值不可改。</summary>
public enum RadarViewMode
{
    /// <summary>固定、放得下整層。</summary>
    WholeFloor = 0,
    FollowPlayer = 1,
}

/// <summary>雷達這一幀能不能用地形畫；不是 <see cref="Ready"/> 就退回房間格畫法。</summary>
public enum RadarTerrainStatus : byte
{
    /// <summary>雷達沒開或座標閘門沒過，沒去查。</summary>
    Off,
    Ready,
    /// <summary>這個區域沒有障礙圖，或本人不在任何一張的範圍裡。</summary>
    NoMap,
    /// <summary>障礙圖的解析度不是 0.5 碼。</summary>
    WrongResolution,
    /// <summary>讀障礙圖或建貼圖失敗（log 有 Warning）；同一張圖這一層不再重試。</summary>
    Failed,
}

/// <summary>雷達地形有沒有依本層實際連通裁剪。</summary>
public enum RadarConnectivity : byte
{
    Off,
    /// <summary>已裁剪：只畫連得到的通道。</summary>
    Applied,
    /// <summary>大廳層沒有內牆，不必裁。</summary>
    Hall,
    /// <summary>房間旗標還沒讀到，畫全部通道。</summary>
    NoRoomFlags,
    /// <summary>連通資料與障礙圖對不上（log 有一行），畫全部通道。</summary>
    Mismatch,
}

/// <summary>雷達的地形貼圖與「看過的地形」遮罩；貼圖的唯一擁有者。只在框架執行緒用。</summary>
/// <remarks>
/// 貼圖在 <c>Framework.Update</c> 換掉或釋放，繪製端每幀重新取 <see cref="Texture"/>、不跨幀留；
/// Dalamud 的 <c>Dispose</c> 本身又延到該幀畫完才真的釋放，已經送出的繪圖指令不會指到死貼圖。
/// </remarks>
public sealed class RadarTerrain
{
    /// <summary>「只畫看過的地形」從走過的路往外亮多遠（碼）。</summary>
    private const float RevealYalms = 15f;

    /// <summary>看過範圍遮罩的格子邊長（碼）＝障礙圖 2×2 像素。</summary>
    private const float RevealCell = 1f;

    private const float RequiredPixelSize = 0.5f;
    private const int NumRooms = RoomCoords.NumRooms;
    private const byte PotdId = 1;

    public RadarTerrainStatus Status { get; private set; }
    public RadarConnectivity Connectivity { get; private set; }

    /// <summary>只借用、不可 Dispose；<see cref="Status"/> 是 <see cref="RadarTerrainStatus.Ready"/> 時才有。</summary>
    public IDalamudTextureWrap? Texture { get; private set; }

    /// <summary>貼圖左上角的世界座標（X,Z）與涵蓋的碼數。</summary>
    public Vector2 Origin => map?.Origin ?? default;
    public Vector2 Size => map?.Size ?? default;

    /// <summary>null＝整張都畫；否則只畫看過的格子。</summary>
    public TerrainRevealMask? Reveal { get; private set; }

    private uint territory;
    private TerrainMap[] maps = [];
    private bool loadFailed;
    private TerrainMap? map;
    private TerrainRevealMask? mask;
    private int maskConverted, maskTrailVersion = -1;
    private int statusLogged; // 本層已經印過哪些退回原因（位元＝RadarTerrainStatus）

    // 每間房：不存在＝0，存在＝0x100｜四向連通位元；揭開房間（Revealed）不影響裁剪，不算進來
    private readonly ushort[] connKey = new ushort[NumRooms];
    private int connFace = int.MinValue;

    /// <summary>這一幀不畫地形；貼圖留著（座標閘門單幀失敗不該重建）。</summary>
    public void Skip() => Status = RadarTerrainStatus.Off;

    /// <summary>每幀一次；呼叫端保證座標閘門已通過。除了換區域、換圖、房間旗標變動以外不配置。</summary>
    public void Update(uint currentTerritory, byte dungeon, byte floor, Vector3 pos, RoomCoords coords, RoomFlags[] rooms, TrailRecorder trail, bool seenOnly)
    {
        if (currentTerritory != territory)
            LoadMaps(currentTerritory);
        Status = Resolve(dungeon, floor, pos, coords, rooms);
        if (Status != RadarTerrainStatus.Ready)
        {
            LogFallback(floor);
            return;
        }
        if (seenOnly)
            SyncMask(trail);
        Reveal = seenOnly ? mask : null;
    }

    /// <summary>換層：釋放貼圖、丟掉看過的範圍，下一幀照新樓層重建。</summary>
    public void Release(TrailRecorder trail)
    {
        LogAlignment(trail);
        ReleaseTexture();
        statusLogged = 0;
    }

    /// <summary>離開深宮、功能關閉、插件卸載：連障礙圖一起丟掉。</summary>
    public void Unload()
    {
        ReleaseTexture();
        statusLogged = 0;
        territory = 0;
        maps = [];
        loadFailed = false;
    }

    private void ReleaseTexture()
    {
        Texture?.Dispose();
        Texture = null;
        map = null;
        mask = Reveal = null;
        maskConverted = 0;
        maskTrailVersion = -1;
        connFace = int.MinValue;
        Connectivity = RadarConnectivity.Off;
        Status = RadarTerrainStatus.Off;
    }

    private void LoadMaps(uint currentTerritory)
    {
        Unload();
        territory = currentTerritory;
        try
        {
            using var s = typeof(RadarTerrain).Assembly.GetManifestResourceStream("DeepDungeonLens.Radar.terrain.zip")
                          ?? throw new InvalidDataException("插件內找不到 terrain.zip");
            maps = TerrainMap.Load(s, currentTerritory);
        }
        catch (Exception e)
        {
            loadFailed = true;
            PluginLog.Warning(e, $"[雷達] 區域 {currentTerritory} 的障礙圖讀取失敗，改用房間格畫法");
        }
    }

    private TerrainMap? Find(Vector3 pos)
    {
        foreach (var m in maps)
        {
            if (m.Contains(pos))
                return m;
        }
        return null;
    }

    private RadarTerrainStatus Resolve(byte dungeon, byte floor, Vector3 pos, RoomCoords coords, RoomFlags[] rooms)
    {
        if (loadFailed)
            return RadarTerrainStatus.Failed;
        if (Find(pos) is not { } found)
            return RadarTerrainStatus.NoMap;
        if (found.PixelSize != RequiredPixelSize)
            return RadarTerrainStatus.WrongResolution;
        if (!ReferenceEquals(found, map))
        {
            ReleaseTexture();
            map = found;
            mask = new TerrainRevealMask(found.Origin, found.Size, RevealCell);
        }
        // 房間旗標或版面變了才重建貼圖；同一個鍵建失敗就不重試。
        if (UpdateConnectivityKey(coords, rooms))
            Rebuild(found, dungeon, floor, coords);
        return Texture != null ? RadarTerrainStatus.Ready : RadarTerrainStatus.Failed;
    }

    private bool UpdateConnectivityKey(RoomCoords coords, RoomFlags[] rooms)
    {
        var changed = coords.FaceId != connFace;
        connFace = coords.FaceId;
        for (var i = 0; i < NumRooms; ++i)
        {
            var f = (ushort)rooms[i];
            var k = (byte)f == 0 ? (ushort)0 : (ushort)(0x100 | (f & 0xF));
            if (k != connKey[i])
            {
                connKey[i] = k;
                changed = true;
            }
        }
        return changed;
    }

    private void Rebuild(TerrainMap m, byte dungeon, byte floor, RoomCoords coords)
    {
        Texture?.Dispose();
        Texture = null;
        var n = m.Width * m.Height;
        var walk = ArrayPool<byte>.Shared.Rent(n);
        var work = ArrayPool<byte>.Shared.Rent(n);
        var queue = ArrayPool<int>.Shared.Rent(n);
        var dist = ArrayPool<int>.Shared.Rent(n);
        var texels = ArrayPool<uint>.Shared.Rent(n);
        try
        {
            Connectivity = BuildTexels(m, coords.Hall, coords.ActiveFace, dungeon == PotdId, connKey,
                                       walk.AsSpan(0, n), work.AsSpan(0, n), queue.AsSpan(0, n), dist.AsSpan(0, n), texels.AsSpan(0, n), out var detail);
            Texture = TextureProvider.CreateFromRaw(RawImageSpecification.Rgba32(m.Width, m.Height), MemoryMarshal.AsBytes(texels.AsSpan(0, n)), $"DeepDungeonLens radar {m.Name}");
            PluginLog.Information($"[雷達] 地形：樓層 {floor}、圖 {m.Name}（{m.Width}×{m.Height}）、版面 {coords.FaceName}、連通 {Connectivity}（{detail}）");
        }
        catch (Exception e)
        {
            PluginLog.Warning(e, $"[雷達] {m.Name} 建地形貼圖失敗，這一層改用房間格畫法");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(walk);
            ArrayPool<byte>.Shared.Return(work);
            ArrayPool<int>.Shared.Return(queue);
            ArrayPool<int>.Shared.Return(dist);
            ArrayPool<uint>.Shared.Return(texels);
        }
    }

    /// <summary>障礙圖＋本層房間旗標→貼圖像素；連通對不上時畫全部通道。純計算，探針直接呼叫。</summary>
    /// <param name="trim">沒記門口的封口收到房間門口。只在死者宮殿做：另外兩座有少數口會切進房間。</param>
    public static RadarConnectivity BuildTexels(TerrainMap m, bool hall, Tileset<Wall>? face, bool trim, ReadOnlySpan<ushort> rooms,
        Span<byte> walk, Span<byte> work, Span<int> queue, Span<int> dist, Span<uint> texels, out string detail)
    {
        detail = "";
        var status = hall ? RadarConnectivity.Hall : RadarConnectivity.Mismatch;
        if (!hall && face != null)
        {
            Span<Vector2> centers = stackalloc Vector2[NumRooms];
            Span<TerrainConnectivity.Door> doors = stackalloc TerrainConnectivity.Door[NumRooms * 4];
            Span<TerrainConnectivity.Seal> seals = stackalloc TerrainConnectivity.Seal[NumRooms * 4];
            Span<TerrainConnectivity.SealSource> sources = stackalloc TerrainConnectivity.SealSource[NumRooms * 4];
            // 中心只用版面表真的有的，不用 RoomCoords 擬合補出來的（補值可差二十幾碼）。
            for (var i = 0; i < NumRooms; ++i)
            {
                var d = face[i];
                centers[i] = d.Center != default ? d.Center.Position : new Vector2(float.NaN);
                doors[i * 4] = Door(d.North);
                doors[i * 4 + 1] = Door(d.South);
                doors[i * 4 + 2] = Door(d.West);
                doors[i * 4 + 3] = Door(d.East);
            }
            var count = TerrainConnectivity.CollectSeals(rooms, doors, centers, seals, true, out _, out _, sources);
            int room, moved = 0;
            var result = trim
                ? TerrainConnectivity.ComputeTrimmed(m.Pixels, m.Width, m.Height, m.BytesPerRow, m.Origin, m.PixelSize, seals[..count], sources[..count],
                                                     rooms, centers, walk, work, queue, dist, out room, out moved, out _)
                : TerrainConnectivity.Compute(m.Pixels, m.Width, m.Height, m.BytesPerRow, m.Origin, m.PixelSize, seals[..count], rooms, centers, walk, queue, out room);
            status = result switch
            {
                TerrainConnectivity.Result.Ok => RadarConnectivity.Applied,
                TerrainConnectivity.Result.NoRooms => RadarConnectivity.NoRoomFlags,
                _ => RadarConnectivity.Mismatch,
            };
            detail = $"{result}、房號 {room}、封口 {count}、收到門口 {moved}";
        }

        if (status == RadarConnectivity.Applied)
            TerrainTexels.Fill(walk, m.Width, m.Height, texels);
        else
            TerrainTexels.Fill(m.Pixels, m.Width, m.Height, m.BytesPerRow, texels);
        return status;

        static TerrainConnectivity.Door Door(Wall w) => w == default ? default : new(w.Position, w.Depth);
    }

    // 遮罩只會變大：路徑抽稀後從頭重掃一次即可（換層時遮罩本身已經整份丟掉）。
    private void SyncMask(TrailRecorder trail)
    {
        if (trail.Version != maskTrailVersion)
        {
            maskTrailVersion = trail.Version;
            maskConverted = 0;
        }
        for (; maskConverted < trail.Count; ++maskConverted)
            mask!.Reveal(new Vector2(trail.X(maskConverted), trail.Z(maskConverted)), RevealYalms);
    }

    private void LogFallback(byte floor)
    {
        var bit = 1 << (int)Status;
        if ((statusLogged & bit) != 0)
            return;
        statusLogged |= bit;
        PluginLog.Information($"[雷達] 地形：樓層 {floor}、區域 {territory} 退回房間格畫法（{Status}，這個區域有 {maps.Length} 張圖）");
    }

    // 障礙圖是國際服資料；走過的路落在擋住像素上的點數，是台服版面對不對得上的實機證據（對得上時接近 0）。
    private void LogAlignment(TrailRecorder trail)
    {
        if (map is not { } m || trail.Count < 10)
            return;
        int inside = 0, blocked = 0;
        for (var i = 0; i < trail.Count; ++i)
        {
            var x = (int)MathF.Floor((trail.X(i) - m.Origin.X) / m.PixelSize);
            var y = (int)MathF.Floor((trail.Z(i) - m.Origin.Y) / m.PixelSize);
            if ((uint)x >= (uint)m.Width || (uint)y >= (uint)m.Height)
                continue;
            ++inside;
            if (TerrainTexels.IsBlocked(m.Pixels, m.BytesPerRow, x, y))
                ++blocked;
        }
        PluginLog.Information($"[雷達] 地形對位（剛清掉的那一層）：圖 {m.Name}，走過的路 {trail.Count} 點、在圖內 {inside} 點、落在擋住的像素上 {blocked} 點");
    }
}
