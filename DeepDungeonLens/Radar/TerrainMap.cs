using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;

namespace DeepDungeonLens.Radar;

/// <summary>
/// 一張障礙圖：1bpp、由上而下的 .bmp，位元 1＝擋住、每列補齊到 4 位元組、最高位元在左；像素 x 往世界 +X、y 往世界 +Z。
/// </summary>
public sealed class TerrainMap
{
    private const int HeaderSize = 14 + 40 + 8;

    public readonly string Name;
    public readonly Vector3 Min, Max;

    /// <summary>左上角的世界座標（X,Z）。</summary>
    public readonly Vector2 Origin;
    public readonly int Width, Height, BytesPerRow;

    /// <summary>一像素幾碼。</summary>
    public readonly float PixelSize;
    public readonly byte[] Pixels;

    public Vector2 Size => new Vector2(Width, Height) * PixelSize;

    public TerrainMap(string name, Vector3 min, Vector3 max, Vector2 origin, ReadOnlySpan<byte> bmp)
    {
        if (bmp.Length < HeaderSize || bmp[0] != 'B' || bmp[1] != 'M' || BitConverter.ToInt16(bmp[28..]) != 1)
            throw new InvalidDataException($"{name} 不是 1bpp 的 bmp");
        Width = BitConverter.ToInt32(bmp[18..]);
        Height = -BitConverter.ToInt32(bmp[22..]);
        var resolution = BitConverter.ToInt32(bmp[38..]); // 每 1024 碼幾像素
        BytesPerRow = (Width + 31) >> 5 << 2;
        if (Width <= 0 || Height <= 0 || resolution <= 0 || bmp.Length < HeaderSize + BytesPerRow * Height)
            throw new InvalidDataException($"{name} 的尺寸不對");
        Name = name;
        Min = min;
        Max = max;
        Origin = origin;
        PixelSize = 1024f / resolution;
        Pixels = bmp.Slice(HeaderSize, BytesPerRow * Height).ToArray();
    }

    public bool Contains(Vector3 p)
        => p.X >= Min.X && p.Y >= Min.Y && p.Z >= Min.Z && p.X <= Max.X && p.Y <= Max.Y && p.Z <= Max.Z;

    /// <summary>從 tools/radar_terrain_build.py 打包的 terrain.zip 讀一個區域的全部障礙圖；沒有這個區域回空陣列。順序有意義：取第一張包含本人位置的。</summary>
    public static TerrainMap[] Load(Stream zip, uint territory)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        using var list = JsonDocument.Parse(Read(archive, "maplist.json"));
        if (!list.RootElement.TryGetProperty(territory.ToString(), out var rows))
            return [];
        var maps = new List<TerrainMap>();
        foreach (var e in rows.EnumerateArray())
        {
            var file = e.GetProperty("File").GetString()!;
            var origin = e.GetProperty("Origin");
            maps.Add(new TerrainMap(file, Vec3(e.GetProperty("Min")), Vec3(e.GetProperty("Max")),
                                    new Vector2(origin[0].GetSingle(), origin[1].GetSingle()), Read(archive, file)));
        }
        return [.. maps];
    }

    private static Vector3 Vec3(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());

    private static byte[] Read(ZipArchive archive, string name)
    {
        using var s = (archive.GetEntry(name) ?? throw new InvalidDataException($"terrain.zip 缺 {name}")).Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
