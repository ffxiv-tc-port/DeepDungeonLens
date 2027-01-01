// 改寫自 BossmodReborn（BSD-3-Clause，Copyright (c) 2022-2024, Andrew Gilewsky）
// Modules/Global/DeepDungeon/AutoClear.cs 的房間座標校驗閘門與 RoomCoordGateNoise.cs；有修改
// （拿掉牆壁、尋路與大廳即時擬合）。原授權全文見 THIRD-PARTY-NOTICES.md。
using System;
using System.Numerics;
using RoomFlags = FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.InstanceContentDeepDungeon.RoomFlags;

namespace DeepDungeonLens.Radar;

public enum RoomCoordState : byte
{
    /// <summary>版面還沒載入，或遊戲還沒回報本人的房號。</summary>
    Unknown,
    Ok,
    /// <summary>寫死的房間座標與本人位置對不上：任何依賴座標的顯示都要退回房間層級。</summary>
    Mismatch,
}

/// <summary>
/// 世界座標 → 房號的換算，以及「這一層的寫死座標能不能信」的閘門。只在框架執行緒用。
/// </summary>
/// <remarks>
/// 座標表是上游從國際服 dump 的；通過條件＝本人離遊戲回報的那一間的中心在容許誤差內，
/// 而且離本人最近的中心就是那一間。兩面鏡像版面都留著，連續 <see cref="FaceSwitchConfirmFrames"/> 幀
/// 指向另一面才換（遊戲回報的版面編號在台服不一定對）。
/// </remarks>
public sealed class RoomCoords
{
    public const int NumRooms = 25;

    private const float ToleranceFloor = 35f;
    private const float ToleranceCap = 80f;
    private const float HallToleranceFactor = 0.75f;
    private const float GridFitMaxResidual = 30f;
    private const int FaceSwitchConfirmFrames = 8;
    private const int HallCellCount = 12;
    private const long HoldMs = 2000;
    private const long CorridorHoldMs = 30000;
    private const long SettleMs = 5000;

    // 天之御柱大廳層的格心線性模型（上游以實機取樣離線擬合；只涵蓋列 1..3、欄 0..3）。
    private const float HohHallOriginX = 222.62f, HohHallSpacingX = 52.81f;
    private const float HohHallOriginZ = 199.52f, HohHallSpacingZ = 51.35f;

    /// <summary>房間中心（世界 X,Z）；NaN＝不知道。</summary>
    public readonly Vector2[] Centers = new Vector2[NumRooms];

    public float Tolerance { get; private set; } = ToleranceFloor;
    public RoomCoordState State { get; private set; }

    /// <summary>本人離遊戲回報那間房中心的距離；-1＝沒算。</summary>
    public float Distance { get; private set; } = -1f;

    /// <summary>格心表每換一次就加一；呼叫端拿來判斷換算過的座標要不要重算。</summary>
    public int Version { get; private set; }

    /// <summary>大廳層（沒有內牆）。</summary>
    public bool Hall => hall;

    /// <summary>目前採用的版面：0／1＝A／B、-1＝沒載入、-2＝大廳。</summary>
    public int FaceId => hall ? -2 : activeFace;

    /// <summary>目前採用的版面表（含門口）；沒載入時是 null。</summary>
    public Tileset<Wall>? ActiveFace => activeFace switch { 0 => faceA, 1 => faceB, _ => null };

    public string FaceName => hall ? "大廳" : activeFace switch { 0 => "A", 1 => "B", _ => "未載入" };

    private (byte Dungeon, byte Floor, byte Tileset) loaded = (255, 255, 255);
    private Tileset<Wall>? faceA, faceB;
    private int activeFace = -1;
    private bool hall;
    private int faceSwitchRoom = -1, faceSwitchStreak;
    private bool everOk;
    private long okAtMs, loadedAtMs;
    private RoomCoordState? loggedState;

    public RoomCoords() => Array.Fill(Centers, new Vector2(float.NaN));

    public void Reset()
    {
        ++Version;
        loaded = (255, 255, 255);
        faceA = faceB = null;
        activeFace = -1;
        hall = false;
        Array.Fill(Centers, new Vector2(float.NaN));
        Tolerance = ToleranceFloor;
        ResetGate(0);
        State = RoomCoordState.Unknown;
        Distance = -1f;
    }

    private void ResetGate(long nowMs)
    {
        faceSwitchRoom = -1;
        faceSwitchStreak = 0;
        everOk = false;
        okAtMs = 0;
        loadedAtMs = nowMs;
        loggedState = null;
    }

    /// <summary>每幀一次（有副作用：換面的連續計數）。<paramref name="reportedRoom"/> 為 -1＝遊戲沒回報本人房號。</summary>
    public void Update(byte dungeon, byte floor, byte tileset, ReadOnlySpan<RoomFlags> rooms, int reportedRoom, Vector2 pos, long nowMs)
    {
        // 換層後 MapData 還沒到之前不能沿用上一層的座標（半套狀態會得到「不通過」而不是「不知道」）。
        if (loaded != (dungeon, floor, tileset))
        {
            if (HasAnyRoom(rooms))
                Load(dungeon, floor, tileset, rooms, nowMs);
            else if (activeFace >= 0)
                Reset();
        }

        if (reportedRoom < 0 || activeFace < 0)
        {
            Finish(RoomCoordState.Unknown, reportedRoom, pos, -1, -1f, nowMs);
            return;
        }

        var score = Score(activeFace == 0 ? faceA : faceB, pos, reportedRoom);
        if (score is not { Ok: true } && faceA != null && faceB != null)
        {
            var other = 1 - activeFace;
            var otherScore = Score(other == 0 ? faceA : faceB, pos, reportedRoom);
            if (otherScore is { Ok: true })
            {
                if (faceSwitchRoom != reportedRoom)
                {
                    faceSwitchRoom = reportedRoom;
                    faceSwitchStreak = 0;
                }
                if (++faceSwitchStreak >= FaceSwitchConfirmFrames)
                {
                    PluginLog.Information($"[雷達] 改用鏡像版面 {(other == 0 ? "A" : "B")}：樓層 {floor}、遊戲回報版面 {tileset}、房號 {reportedRoom}");
                    ApplyFace(other, rooms);
                    faceSwitchStreak = 0;
                    score = Score(other == 0 ? faceA : faceB, pos, reportedRoom);
                }
            }
            else
            {
                faceSwitchStreak = 0;
            }
        }
        else
        {
            faceSwitchStreak = 0;
        }

        if (score is not { } s)
            Finish(RoomCoordState.Unknown, reportedRoom, pos, -1, -1f, nowMs);
        else
            Finish(s.Ok ? RoomCoordState.Ok : RoomCoordState.Mismatch, reportedRoom, pos, s.Nearest, s.Distance, nowMs);
    }

    /// <summary>離 <paramref name="p"/> 最近、而且在容許誤差內的房間；沒有回 -1。</summary>
    public int NearestRoom(Vector2 p)
    {
        var best = -1;
        var bestSq = Tolerance * Tolerance;
        for (var i = 0; i < NumRooms; ++i)
        {
            var c = Centers[i];
            if (!float.IsFinite(c.X))
                continue;
            var dsq = Vector2.DistanceSquared(c, p);
            if (dsq < bestSq)
            {
                bestSq = dsq;
                best = i;
            }
        }
        return best;
    }

    /// <summary>世界座標 → 房號與格內像素偏移；閘門沒過時一律回 false（不准拿錯的座標去歸屬）。</summary>
    public bool TryPlace(Vector2 world, float limit, out int room, out Vector2 offset, out bool clamped)
    {
        room = State == RoomCoordState.Ok ? NearestRoom(world) : -1;
        if (room < 0)
        {
            offset = default;
            clamped = false;
            return false;
        }
        var d = world - Centers[room];
        offset = MinimapGeometry.CellOffset(d.X, d.Y, limit, out clamped);
        return true;
    }

    private void Finish(RoomCoordState raw, int reportedRoom, Vector2 pos, int nearest, float distance, long nowMs)
    {
        var state = raw;
        if (raw == RoomCoordState.Ok)
        {
            everOk = true;
            okAtMs = nowMs;
        }
        else if (everOk)
        {
            // 通過過的樓層：單幀失敗先撐 2 秒；人在相鄰兩房之間的走廊最多撐 30 秒。
            var held = nowMs - okAtMs;
            if (held < HoldMs || (raw == RoomCoordState.Mismatch && held < CorridorHoldMs && IsNeighbourCorridor(reportedRoom, nearest, distance)))
                state = RoomCoordState.Ok;
        }

        // 剛進樓層人還在傳送落點：不評估。
        if (state == RoomCoordState.Mismatch && !everOk && nowMs - loadedAtMs < SettleMs)
        {
            state = RoomCoordState.Unknown;
            distance = -1f;
        }

        State = state;
        Distance = distance;
        if (loggedState == state)
            return;
        loggedState = state;
        if (state == RoomCoordState.Ok || (state == RoomCoordState.Mismatch && !(everOk && distance >= 0f && distance <= Tolerance * 2f)))
            PluginLog.Information($"[雷達] 房間座標校驗{(state == RoomCoordState.Ok ? "通過" : "不通過")}：樓層 {loaded.Floor}、版面 {FaceName}、" +
                                  $"回報房號 {reportedRoom}、本人 ({pos.X:f1}, {pos.Y:f1})、距該房中心 {distance:f1}、最近房 {nearest}、容許 {Tolerance:f1}");
    }

    private bool IsNeighbourCorridor(int reportedRoom, int nearest, float distance)
    {
        if (!(distance >= 0f && distance <= Tolerance * 2f) || (uint)reportedRoom >= NumRooms || (uint)nearest >= NumRooms)
            return false;
        return Math.Abs(reportedRoom / 5 - nearest / 5) + Math.Abs(reportedRoom % 5 - nearest % 5) <= 1;
    }

    private (float Distance, int Nearest, bool Ok)? Score(Tileset<Wall>? face, Vector2 pos, int reportedRoom)
    {
        if (face == null)
            return null;
        var reported = face[reportedRoom].Center;
        if (reported == default)
            return null;
        var distance = Vector2.Distance(reported.Position, pos);
        var nearest = -1;
        var bestSq = float.MaxValue;
        for (var i = 0; i < NumRooms; ++i)
        {
            var c = face[i].Center;
            if (c == default)
                continue;
            var dsq = Vector2.DistanceSquared(c.Position, pos);
            if (dsq < bestSq)
            {
                bestSq = dsq;
                nearest = i;
            }
        }
        return (distance, nearest, distance <= Tolerance && nearest == reportedRoom);
    }

    private void Load(byte dungeon, byte floor, byte tileset, ReadOnlySpan<RoomFlags> rooms, long nowMs)
    {
        loaded = (dungeon, floor, tileset);
        ++Version;
        faceA = faceB = null;
        activeFace = -1;
        Array.Fill(Centers, new Vector2(float.NaN));
        Tolerance = ToleranceFloor;
        ResetGate(nowMs);

        // 大廳層用 MapData 的形狀判（台服大廳回報的版面編號是 0，不能拿來判）。
        hall = DetectHall(rooms);
        if (hall)
        {
            if (dungeon == 2 && BuildHohHallFace(rooms) is { } hallFace)
            {
                faceA = hallFace;
                ApplyFace(0, rooms);
            }
            else
            {
                PluginLog.Information($"[雷達] 大廳層沒有格心表：迷宮 {dungeon}、樓層 {floor}，本層只畫房間層級。");
            }
            return;
        }

        if (!LoadedFloors.Walls.TryGetValue($"{dungeon}.{floor / 10 + 1}", out var table))
            return;
        faceA = table.RoomsA;
        faceB = table.RoomsB;
        ApplyFace(tileset == 1 ? 1 : 0, rooms);
    }

    private void ApplyFace(int face, ReadOnlySpan<RoomFlags> rooms)
    {
        var tileset = face == 0 ? faceA : faceB;
        if (tileset == null)
            return;
        activeFace = face;
        ++Version;
        for (var i = 0; i < NumRooms; ++i)
        {
            var c = tileset[i].Center;
            Centers[i] = c != default ? c.Position : new Vector2(float.NaN);
        }
        FillMissingCenters(rooms);
        Tolerance = ComputeTolerance();
    }

    private static bool IsGridCorner(int room) => room is 0 or 4 or 20 or 24;

    // 版面表缺格時用 X＝a+b·col、Z＝a+b·row 擬合補上；殘差太大就不補。四角永遠不是房間。
    private void FillMissingCenters(ReadOnlySpan<RoomFlags> rooms)
    {
        var (n, sumCol, sumColSq, sumX, sumColX) = (0, 0f, 0f, 0f, 0f);
        var (sumRow, sumRowSq, sumZ, sumRowZ) = (0f, 0f, 0f, 0f);
        Span<bool> seenCol = stackalloc bool[5];
        Span<bool> seenRow = stackalloc bool[5];
        int distinctCols = 0, distinctRows = 0;
        for (var i = 0; i < NumRooms; ++i)
        {
            var c = Centers[i];
            if (!float.IsFinite(c.X))
                continue;
            float row = i / 5, col = i % 5;
            ++n;
            sumCol += col; sumColSq += col * col; sumX += c.X; sumColX += col * c.X;
            sumRow += row; sumRowSq += row * row; sumZ += c.Y; sumRowZ += row * c.Y;
            if (!seenCol[i % 5]) { seenCol[i % 5] = true; ++distinctCols; }
            if (!seenRow[i / 5]) { seenRow[i / 5] = true; ++distinctRows; }
        }
        if (distinctCols < 2 || distinctRows < 2)
            return;
        var denX = n * sumColSq - sumCol * sumCol;
        var denZ = n * sumRowSq - sumRow * sumRow;
        if (Math.Abs(denX) < 1e-3f || Math.Abs(denZ) < 1e-3f)
            return;
        var bx = (n * sumColX - sumCol * sumX) / denX;
        var ax = (sumX - bx * sumCol) / n;
        var bz = (n * sumRowZ - sumRow * sumZ) / denZ;
        var az = (sumZ - bz * sumRow) / n;
        for (var i = 0; i < NumRooms; ++i)
        {
            var c = Centers[i];
            if (!float.IsFinite(c.X))
                continue;
            if (Math.Max(Math.Abs(ax + bx * (i % 5) - c.X), Math.Abs(az + bz * (i / 5) - c.Y)) > GridFitMaxResidual)
                return;
        }
        for (var i = 0; i < NumRooms; ++i)
        {
            if (float.IsFinite(Centers[i].X) || (byte)rooms[i] == 0 || IsGridCorner(i))
                continue;
            Centers[i] = new Vector2(ax + bx * (i % 5), az + bz * (i / 5));
        }
    }

    // 截斷距離＝最大的「最近鄰房距」的一半＋8 碼；只決定「離所有房都太遠＝不在任何房」。
    private float ComputeTolerance()
    {
        var maxNearest = 0f;
        for (var i = 0; i < NumRooms; ++i)
        {
            var a = Centers[i];
            if (!float.IsFinite(a.X))
                continue;
            var bestSq = float.MaxValue;
            for (var j = 0; j < NumRooms; ++j)
            {
                var b = Centers[j];
                if (i == j || !float.IsFinite(b.X))
                    continue;
                bestSq = Math.Min(bestSq, Vector2.DistanceSquared(a, b));
            }
            if (bestSq < float.MaxValue)
                maxNearest = Math.Max(maxNearest, MathF.Sqrt(bestSq));
        }
        return Math.Clamp(maxNearest * (hall ? HallToleranceFactor : 0.5f) + 8f, ToleranceFloor, ToleranceCap);
    }

    private static bool HasAnyRoom(ReadOnlySpan<RoomFlags> rooms)
    {
        foreach (var r in rooms)
            if ((byte)r != 0)
                return true;
        return false;
    }

    // 大廳＝剛好 12 格、填滿外接矩形、每對相鄰格兩側的連通旗標都有。
    private static bool DetectHall(ReadOnlySpan<RoomFlags> rooms)
    {
        int count = 0, minRow = 5, maxRow = -1, minCol = 5, maxCol = -1;
        for (var i = 0; i < NumRooms; ++i)
        {
            if ((byte)rooms[i] == 0)
                continue;
            ++count;
            minRow = Math.Min(minRow, i / 5); maxRow = Math.Max(maxRow, i / 5);
            minCol = Math.Min(minCol, i % 5); maxCol = Math.Max(maxCol, i % 5);
        }
        if (count != HallCellCount || (maxRow - minRow + 1) * (maxCol - minCol + 1) != count)
            return false;
        for (var row = minRow; row <= maxRow; ++row)
        {
            for (var col = minCol; col <= maxCol; ++col)
            {
                var cur = rooms[row * 5 + col];
                if (row < maxRow && (!cur.HasFlag(RoomFlags.ConnectionS) || !rooms[(row + 1) * 5 + col].HasFlag(RoomFlags.ConnectionN)))
                    return false;
                if (col < maxCol && (!cur.HasFlag(RoomFlags.ConnectionE) || !rooms[row * 5 + col + 1].HasFlag(RoomFlags.ConnectionW)))
                    return false;
            }
        }
        return true;
    }

    private static Tileset<Wall>? BuildHohHallFace(ReadOnlySpan<RoomFlags> rooms)
    {
        var data = new RoomData<Wall>[NumRooms];
        for (var i = 0; i < NumRooms; ++i)
        {
            Wall center = default;
            if ((byte)rooms[i] != 0)
            {
                int row = i / 5, col = i % 5;
                if (row is < 1 or > 3 || col > 3)
                    return null;
                center = new Wall(new Vector2(HohHallOriginX + HohHallSpacingX * col, HohHallOriginZ + HohHallSpacingZ * row), 0.25f);
            }
            data[i] = new RoomData<Wall>(center, default, default, default, default);
        }
        return new Tileset<Wall>(data);
    }
}
