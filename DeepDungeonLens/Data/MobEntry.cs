using System;
using System.Collections.Frozen;

namespace DeepDungeonLens.Data;

[Flags]
internal enum MobFlags : byte
{
    None = 0,
    Patrol = 1,
    BossOrAdd = 2,
    Special = 4,
    HasWeakness = 8,
    HasMonsterDex = 16,
}

/// <summary>
/// 一隻怪的內建資料；鍵＝BNpcName id（<c>IBattleNpc.NameId</c>）。由 <c>tools/dd_data_build.py</c> 產生，-1＝來源沒有這項資料。
/// </summary>
/// <param name="Aggro">NecroLens 感知（套用 overrides 後）：0 視覺、1 聽覺、2 範圍。</param>
/// <param name="Danger">NecroLens 危險度：0 容易、1 注意、2 危險。</param>
/// <param name="Threat">MonsterDex 威脅：1 容易、2 注意、3 危險、4 極度危險。</param>
/// <param name="MdAggro">MonsterDex 感知：0 未定、1 視覺、2 聽覺、3 範圍、4 頭目、5 嗜血、6 魔法。</param>
/// <param name="Weakness">MonsterDex 內部弱點位元（含「不確定」位），與 IPC 位元順序不同。</param>
/// <param name="Vulnerabilities">對外 IPC 的值，契約同 <c>MonsterDex.GetMobVulnerabilities</c>。</param>
/// <param name="Dungeon">0 未知、1 死者宮殿、2 天之御柱、3 正統優雷卡、4 朝聖者之路。</param>
internal readonly record struct MobEntry(
    sbyte Aggro, sbyte Danger, MobFlags Flags, sbyte Threat, sbyte MdAggro, ushort Weakness, sbyte Vulnerabilities, byte Dungeon)
{
    public bool HasNecroLens => Aggro >= 0;
    public bool Has(MobFlags f) => (Flags & f) == f;
}

/// <summary>MonsterDex 的內部弱點位元；「不確定」＝基礎位元 | (基礎位元 &lt;&lt; 6)。</summary>
[Flags]
internal enum Weakness : ushort
{
    None = 0x00,
    Stun = 0x01,
    Heavy = 0x02,
    Slow = 0x04,
    Sleep = 0x08,
    Bind = 0x10,
    Undead = 0x20,
    StunUnknown = 0x40 | Stun,
    HeavyUnknown = 0x80 | Heavy,
    SlowUnknown = 0x100 | Slow,
    SleepUnknown = 0x200 | Sleep,
    BindUnknown = 0x400 | Bind,
    UndeadUnknown = 0x800 | Undead,
}

/// <summary>內建資料的唯讀入口；全部是不可變表，任何執行緒都可以讀。</summary>
internal static partial class DdData
{
    public static readonly FrozenDictionary<uint, MobEntry> Mobs = BuildMobs();
    public static readonly FrozenDictionary<uint, string> Notes = BuildNotes();
    public static readonly FrozenDictionary<string, string> FloorGuides = BuildFloorGuides();
    private static readonly FrozenDictionary<int, int> FloorRemap = BuildFloorRemap();

    public static bool TryGet(uint nameId, out MobEntry entry) => Mobs.TryGetValue(nameId, out entry);

    /// <summary>契約同 <c>MonsterDex.GetMobVulnerabilities</c>：-1＝不知道；否則 bit0 眩暈、bit1 加重、bit2 睡眠、bit3 束縛、bit4 減速。</summary>
    public static int GetVulnerabilities(uint nameId) => Mobs.TryGetValue(nameId, out var e) ? e.Vulnerabilities : -1;

    /// <summary>契約同 <c>MonsterDex.GetMobThreat</c>：1～4，-1＝不知道。</summary>
    public static int GetThreat(uint nameId) => Mobs.TryGetValue(nameId, out var e) ? e.Threat : -1;

    /// <summary>樓層指南的鍵（例 <c>PotD1</c>）；這一層沒有指南回 null。</summary>
    public static string? FloorGuide(byte dungeon, int floor)
    {
        var prefix = dungeon switch { 1 => "PotD", 2 => "HoH", 3 => "EO", 4 => "PT", _ => null };
        if (prefix == null) return null;
        var start = FloorRemap.TryGetValue(dungeon * 1000 + floor, out var s) ? s : floor;
        return FloorGuides.TryGetValue(prefix + start, out var text) ? text : null;
    }
}
