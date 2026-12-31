// 改寫自 BossmodReborn（BSD-3-Clause，Copyright (c) 2022-2024, Andrew Gilewsky）
// Modules/Global/DeepDungeon/LevelData.cs；有修改（座標改用 Vector2、拿掉沒用到的 Map／ToString）。原授權全文見 THIRD-PARTY-NOTICES.md。
using System.Numerics;

namespace DeepDungeonLens.Radar;

public sealed record class Floor<T>(uint DungeonId, uint Floorset, Tileset<T> RoomsA, Tileset<T> RoomsB);

public sealed record class Tileset<T>(RoomData<T>[] Rooms)
{
    public RoomData<T> this[int index] => Rooms[index];
}

public sealed record class RoomData<T>(T Center, T North, T South, T West, T East);

/// <summary>Position 是世界座標 (X, Z)；<c>default</c>＝版面表沒有這一格。</summary>
public readonly record struct Wall(Vector2 Position, float Depth);
