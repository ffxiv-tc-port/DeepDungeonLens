// 改寫自 BossmodReborn（BSD-3-Clause，Copyright (c) 2022-2024, Andrew Gilewsky）
// Modules/Global/DeepDungeon/MinimapGeometry.cs；有修改。原授權全文見 THIRD-PARTY-NOTICES.md。
using System;
using System.Numerics;

namespace DeepDungeonLens.Radar;

public static class MinimapGeometry
{
    public const int GridCells = 5;

    public const float CellPixels = 88f;

    public const float CellHalfPixels = CellPixels * 0.5f;

    public const float GridPixels = CellPixels * GridCells;

    public const float PixelsPerYalm = CellPixels / RoomYalms;

    /// <summary>一格房間的邊長（碼）。</summary>
    public const float RoomYalms = 55f;

    // 世界 +X＝東＝畫面右、+Z＝南＝畫面下；一格 55 碼畫成 88 像素。
    public static Vector2 CellOffset(float dx, float dz, float limit, out bool clamped)
    {
        var off = new Vector2(dx * PixelsPerYalm, dz * PixelsPerYalm);
        clamped = MathF.Abs(off.X) > limit || MathF.Abs(off.Y) > limit;
        return Vector2.Clamp(off, new Vector2(-limit), new Vector2(limit));
    }

    public static float PixelScale(float fontSize) => MathF.Max(1f, MathF.Round(CellPixels * fontSize / 16f)) / CellPixels;

    public static Vector2 GridPoint(int room, Vector2 cellOffset)
        => new Vector2(room % GridCells * CellPixels + CellHalfPixels, room / GridCells * CellPixels + CellHalfPixels) + cellOffset;

    public static int RoomAtGridPoint(Vector2 p)
    {
        if (!(p.X >= 0f && p.Y >= 0f && p.X < GridPixels && p.Y < GridPixels))
            return -1;
        return (int)(p.Y / CellPixels) * GridCells + (int)(p.X / CellPixels);
    }

    public static Vector2 FacingOnMap(float rotationRad) => new(MathF.Sin(rotationRad), MathF.Cos(rotationRad));

    /// <summary>離 <paramref name="world"/> 最近、在 <paramref name="maxDistance"/> 內的房間中心；NaN 的不算，沒有回 -1。</summary>
    public static int NearestRoomCenter(Vector2 world, ReadOnlySpan<Vector2> centers, float maxDistance)
    {
        var best = -1;
        var bestSq = maxDistance * maxDistance;
        for (var i = 0; i < centers.Length; ++i)
        {
            // NaN 的比較恆假
            var dsq = Vector2.DistanceSquared(centers[i], world);
            if (dsq < bestSq)
            {
                bestSq = dsq;
                best = i;
            }
        }
        return best;
    }

    /// <summary>全部房間中心（NaN 的不算）的外接矩形再往外 <paramref name="margin"/>；一間都沒有回 false。</summary>
    public static bool FloorBounds(ReadOnlySpan<Vector2> centers, float margin, out Vector2 min, out Vector2 max)
    {
        min = new(float.MaxValue);
        max = new(float.MinValue);
        var any = false;
        foreach (var c in centers)
        {
            if (!float.IsFinite(c.X) || !float.IsFinite(c.Y))
                continue;
            min = Vector2.Min(min, c);
            max = Vector2.Max(max, c);
            any = true;
        }
        min -= new Vector2(margin);
        max += new Vector2(margin);
        return any;
    }

    /// <summary>世界朝向的扇形在畫面上的起訖角（ImGui 慣例：0＝右、順時針）。</summary>
    public static (float Min, float Max) ConeScreenArc(float rotationRad, float halfAngleRad)
    {
        var mid = MathF.PI * 0.5f - rotationRad;
        return (mid - halfAngleRad, mid + halfAngleRad);
    }

    public static int ChestsNotOpened(int seen, int opened) => Math.Max(0, seen - Math.Max(0, opened));

    // 開箱者的遊戲房號優先；0 與四角不是房間（負值被當 0 送來），只能退回最近房間中心。
    public static int OpenedChestRoom(int openerRoom, int nearestRoom, out bool byOpener)
    {
        byOpener = openerRoom is > 0 and < GridCells * GridCells and not (4 or 20 or 24);
        return byOpener ? openerRoom : nearestRoom;
    }

    public static bool NextTrailRun(ReadOnlySpan<Vector2> points, ReadOnlySpan<bool> breaks, ref int from, out int start, out int count)
    {
        var n = Math.Min(points.Length, breaks.Length);
        while (from < n)
        {
            if (!float.IsFinite(points[from].X))
            {
                ++from;
                continue;
            }
            var end = from + 1;
            while (end < n && float.IsFinite(points[end].X) && !breaks[end])
                ++end;
            start = from;
            count = end - from;
            from = end;
            if (count >= 2)
                return true;
        }
        start = count = 0;
        return false;
    }
}

/// <summary>地圖座標→螢幕的換算。<see cref="IsWorld"/>＝地圖座標就是世界座標（X,Z），Zoom 是每碼幾像素；否則是 5×5 網格像素。</summary>
public readonly record struct MinimapView(Vector2 Origin, Vector2 Size, Vector2 Focus, float Zoom, float Scale, bool IsWorld = false)
{
    public static MinimapView Whole(Vector2 origin, float scale)
    {
        scale = scale > 0f ? scale : 1f;
        return new(origin, new Vector2(MinimapGeometry.GridPixels * scale), new Vector2(MinimapGeometry.GridPixels * 0.5f), scale, scale);
    }

    public static MinimapView Radar(Vector2 origin, Vector2 focus, float visibleRooms, float scale)
    {
        scale = scale > 0f ? scale : 1f;
        return new(origin, new Vector2(MinimapGeometry.GridPixels * scale), focus, scale * MinimapGeometry.GridCells / Math.Clamp(visibleRooms, 2f, 5f), scale);
    }

    /// <summary>世界座標視圖：以 <paramref name="focusWorld"/> 為中心，橫向放得下 <paramref name="visibleRooms"/> 格房間。</summary>
    public static MinimapView RadarWorld(Vector2 origin, Vector2 focusWorld, float visibleRooms, float scale)
    {
        scale = scale > 0f ? scale : 1f;
        return new(origin, new Vector2(MinimapGeometry.GridPixels * scale), focusWorld,
            scale * MinimapGeometry.GridCells / Math.Clamp(visibleRooms, 2f, 5f) * MinimapGeometry.PixelsPerYalm, scale, true);
    }

    /// <summary>世界座標視圖：固定、放得下整層；樓層小時最多放大到橫向 <paramref name="maxVisibleRooms"/> 格房間。</summary>
    public static MinimapView FloorWorld(Vector2 origin, Vector2 worldMin, Vector2 worldMax, float maxVisibleRooms, float scale)
    {
        scale = scale > 0f ? scale : 1f;
        var size = MinimapGeometry.GridPixels * scale;
        var extent = MathF.Max(MathF.Max(worldMax.X - worldMin.X, worldMax.Y - worldMin.Y), Math.Clamp(maxVisibleRooms, 2f, 5f) * MinimapGeometry.RoomYalms);
        return new(origin, new Vector2(size), (worldMin + worldMax) * 0.5f, size / extent, scale, true);
    }

    public Vector2 ToScreen(Vector2 grid) => Origin + Size * 0.5f + (grid - Focus) * Zoom;

    public Vector2 ToGrid(Vector2 screen) => Focus + (screen - Origin - Size * 0.5f) / Zoom;
}

public sealed class TrailRecorder
{
    private readonly float[] _x;
    private readonly float[] _z;
    private readonly bool[] _break;
    private readonly float _baseSpacing;
    private readonly float _breakDistance;
    private float _spacing;
    private bool _hasLast;
    private float _lastX, _lastZ;

    public TrailRecorder(int capacity, float spacing, float breakDistance)
    {
        if (capacity < 4)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _x = new float[capacity];
        _z = new float[capacity];
        _break = new bool[capacity];
        _baseSpacing = _spacing = spacing;
        _breakDistance = breakDistance;
    }

    public int Capacity => _x.Length;
    public int Count { get; private set; }

    public int Version { get; private set; }

    public float X(int i) => _x[i];
    public float Z(int i) => _z[i];

    public bool IsBreak(int i) => _break[i];

    public ReadOnlySpan<bool> Breaks => _break.AsSpan(0, Count);

    public void Clear()
    {
        Count = 0;
        _hasLast = false;
        _spacing = _baseSpacing;
        ++Version;
    }

    public bool Observe(float x, float z)
    {
        var jumped = _hasLast && Dist2(_lastX, _lastZ, x, z) > _breakDistance * _breakDistance;
        _hasLast = true;
        _lastX = x;
        _lastZ = z;

        if (Count > 0 && !jumped && Dist2(_x[Count - 1], _z[Count - 1], x, z) < _spacing * _spacing)
            return false;

        if (Count == _x.Length)
            Decimate();

        _x[Count] = x;
        _z[Count] = z;
        _break[Count] = Count == 0 || jumped;
        ++Count;
        return true;
    }

    // 留偶數點；被丟掉的點若是段落起點，斷點移到下一個留下的點，免得兩段被接成一條直線。
    private void Decimate()
    {
        var n = 0;
        var pendingBreak = false;
        for (var i = 0; i < Count; ++i)
        {
            pendingBreak |= _break[i];
            if ((i & 1) != 0 && i != Count - 1)
                continue;
            _x[n] = _x[i];
            _z[n] = _z[i];
            _break[n] = pendingBreak;
            pendingBreak = false;
            ++n;
        }
        Count = n;
        _spacing *= 2f;
        ++Version;
    }

    private static float Dist2(float ax, float az, float bx, float bz)
    {
        var dx = ax - bx;
        var dz = az - bz;
        return dx * dx + dz * dz;
    }
}

public sealed class FogGrid
{
    public const int SubPerCell = 8;
    public const int SubCount = MinimapGeometry.GridCells * SubPerCell;
    public const float SubPixels = MinimapGeometry.CellPixels / SubPerCell;

    // 每個房間一個 ulong，位元＝格內 (sy%8)*8+(sx%8)
    private readonly ulong[] _bits = new ulong[MinimapGeometry.GridCells * MinimapGeometry.GridCells];

    public void Clear() => Array.Clear(_bits);

    public bool IsRevealed(int sx, int sy)
    {
        if ((uint)sx >= SubCount || (uint)sy >= SubCount)
            return false;
        var (room, bit) = Index(sx, sy);
        return (_bits[room] & (1ul << bit)) != 0;
    }

    public void Reveal(Vector2 gridPx, float radiusPx)
    {
        if (!float.IsFinite(gridPx.X) || !float.IsFinite(gridPx.Y) || !(radiusPx > 0f))
            return;
        var sx0 = Math.Max(0, (int)MathF.Floor((gridPx.X - radiusPx) / SubPixels));
        var sx1 = Math.Min(SubCount - 1, (int)MathF.Floor((gridPx.X + radiusPx) / SubPixels));
        var sy0 = Math.Max(0, (int)MathF.Floor((gridPx.Y - radiusPx) / SubPixels));
        var sy1 = Math.Min(SubCount - 1, (int)MathF.Floor((gridPx.Y + radiusPx) / SubPixels));
        var r2 = radiusPx * radiusPx;
        for (var sy = sy0; sy <= sy1; ++sy)
        {
            var cy = (sy + 0.5f) * SubPixels - gridPx.Y;
            for (var sx = sx0; sx <= sx1; ++sx)
            {
                var cx = (sx + 0.5f) * SubPixels - gridPx.X;
                if (cx * cx + cy * cy > r2)
                    continue;
                var (room, bit) = Index(sx, sy);
                _bits[room] |= 1ul << bit;
            }
        }
    }

    private static (int Room, int Bit) Index(int sx, int sy)
        => (sy / SubPerCell * MinimapGeometry.GridCells + sx / SubPerCell, sy % SubPerCell * SubPerCell + sx % SubPerCell);
}
