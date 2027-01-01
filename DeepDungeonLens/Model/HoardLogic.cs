using System;

namespace DeepDungeonLens.Model;

// 寶藏統計與提示的純邏輯（不碰遊戲）。規則改寫自 HoardFarm（MIT，Jukkales；ffxiv-tc-port 分支）。
// 不變式：「讀不到」一律是 Unknown／null，不可折成「沒有」。

/// <summary>這一層的寶藏狀態。感知效果會延續、訊息可能重送，所以「要不要計數」由這裡判：每層各只回一次 true。</summary>
public sealed class HoardFloorState
{
    /// <summary>感知的結果：true 有、false 沒有、null 不知道。</summary>
    public bool? OnFloor { get; private set; }
    public bool Found { get; private set; }

    /// <returns>這一層第一次收到感知結果＝要計數。</returns>
    public bool Sense(bool onFloor)
    {
        var first = OnFloor == null;
        OnFloor = onFloor;
        return first;
    }

    /// <returns>這一層第一次收到「發現／獲得」＝要計數。</returns>
    public bool MarkFound()
    {
        var first = !Found;
        Found = true;
        return first;
    }

    public void Reset()
    {
        OnFloor = null;
        Found = false;
    }
}

public enum StoneVerdict { Unknown, Use, BossFloor, StoneBanned, ItemsBanned, NoneHeld }

/// <param name="Slot">0 起算；只有 <see cref="StoneVerdict.Use"/> 時有意義。</param>
/// <param name="Kind">那一格的 DeepDungeonMagicStone 列號。</param>
public readonly record struct StoneAdvice(StoneVerdict Verdict, int Slot = -1, byte Kind = 0);

public enum PrepState { Unknown, Missing, Held, Active }

/// <summary>主視窗寶藏提示的一次快照；預設值＝全部不明。</summary>
public readonly record struct HoardHint
{
    public byte Floor { get; init; }
    /// <summary>這個深宮有魔石與隱形（只有天之御柱）。</summary>
    public bool HasStones { get; init; }
    public bool? ItemsBanned { get; init; }
    public StoneAdvice Stone { get; init; }
    public string? StoneName { get; init; }
    public PrepState Intuition { get; init; }
    public PrepState Concealment { get; init; }
    public PrepState Safety { get; init; }

    public bool? Prepared => HoardRules.Prepared(Intuition, Concealment, Safety, Stone.Verdict);
}

public static class HoardRules
{
    /// <summary>DeepDungeonMagicStone 第 4 列（奧汀）：找寶藏時留到最後才用。</summary>
    public const byte OdinStone = 4;

    /// <summary>held＝導演的三格（值＝列號，0＝空格）。依格子順序先用奧汀以外的，只剩奧汀才用奧汀；沒有就回 -1。</summary>
    public static int PickStoneSlot(ReadOnlySpan<byte> held)
    {
        var fallback = -1;
        for (var i = 0; i < held.Length; i++)
        {
            if (held[i] == 0) continue;
            if (held[i] != OdinStone) return i;
            if (fallback < 0) fallback = i;
        }

        return fallback;
    }

    public static int HeldCount(ReadOnlySpan<byte> held)
    {
        var n = 0;
        foreach (var kind in held)
            if (kind != 0) n++;
        return n;
    }

    /// <param name="stoneBanned">身上有沒有「禁用魔石」；null＝讀不到狀態。</param>
    /// <param name="itemsBanned">身上有沒有「禁止使用道具」；null＝讀不到狀態。</param>
    public static StoneAdvice AdviseStone(int floor, bool? stoneBanned, bool? itemsBanned, ReadOnlySpan<byte> held)
    {
        if (floor <= 0) return default;
        foreach (var kind in held)
            if (kind > OdinStone) return default;

        if (floor % 10 == 0) return new(StoneVerdict.BossFloor);
        if (stoneBanned == null || itemsBanned == null) return default;
        if (stoneBanned.Value) return new(StoneVerdict.StoneBanned);
        if (itemsBanned.Value) return new(StoneVerdict.ItemsBanned);
        var slot = PickStoneSlot(held);
        return slot < 0 ? new(StoneVerdict.NoneHeld) : new(StoneVerdict.Use, slot, held[slot]);
    }

    /// <summary>備齊＝有感知，而且有隱形或（咒印解除＋能用的魔石）。有一項不明就可能回 null（＝不知道）。</summary>
    public static bool? Prepared(PrepState intuition, PrepState concealment, PrepState safety, StoneVerdict stone)
    {
        bool? stoneUsable = stone == StoneVerdict.Unknown ? null : stone == StoneVerdict.Use;
        return And(Has(intuition), Or(Has(concealment), And(Has(safety), stoneUsable)));
    }

    private static bool? Has(PrepState s) => s == PrepState.Unknown ? null : s != PrepState.Missing;
    private static bool? And(bool? a, bool? b) => a == false || b == false ? false : a == null || b == null ? null : true;
    private static bool? Or(bool? a, bool? b) => a == true || b == true ? true : a == null || b == null ? null : false;

    /// <summary>有寶藏率（0～1）；沒有感知過回 null。</summary>
    public static double? HoardRate(int yes, int no) => yes + no <= 0 ? null : yes / (double)(yes + no);

    /// <summary>平均每個寶藏花幾秒；沒挖到過或沒有時間紀錄回 null。</summary>
    public static long? SecondsPerHoard(long seconds, int found) => found <= 0 || seconds <= 0 ? null : seconds / found;

    /// <summary>成就還要多久；沒有平均時間回 null，已達成回 0。</summary>
    public static long? AchievementRemaining(uint current, uint max, long? secondsPerHoard) =>
        current >= max ? 0 : secondsPerHoard == null ? null : (max - current) * secondsPerHoard.Value;
}
