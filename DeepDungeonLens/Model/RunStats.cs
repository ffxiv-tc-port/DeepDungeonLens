using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepDungeonLens.Model;

// 本檔假設與契約：
// - 統計只存在本機 stats.json，不送任何地方。欄位只增不改名：舊檔缺的鍵讀成 0。
// - 依深宮分開記（鍵＝DungeonKey）；寶藏三個欄位與時間的口徑照 HoardFarm 併入設計的「被動統計」，之後的寶藏統計直接共用。
// - 全部只在框架執行緒讀寫。

public sealed class StatCounters
{
    public int Kills { get; set; }
    public int Chests { get; set; }
    public int Pomanders { get; set; }
    public int Magicite { get; set; }
    public int Potions { get; set; }
    public int Traps { get; set; }
    public int Revives { get; set; }
    public int HoardYes { get; set; }
    public int HoardNo { get; set; }
    public int HoardFound { get; set; }
    public int FloorsCleared { get; set; }
    public long Seconds { get; set; }
}

public sealed class FloorTimeStat
{
    public int Count { get; set; }
    public long TotalSeconds { get; set; }
    public int BestSeconds { get; set; }
    public int LastSeconds { get; set; }

    [JsonIgnore]
    public int AverageSeconds => Count <= 0 ? 0 : (int)(TotalSeconds / Count);

    public void Add(int seconds)
    {
        Count++;
        TotalSeconds += seconds;
        LastSeconds = seconds;
        if (BestSeconds <= 0 || seconds < BestSeconds) BestSeconds = seconds;
    }
}

public sealed class DungeonStats
{
    public StatCounters Total { get; set; } = new();
    public int BestFloor { get; set; }

    /// <summary>樓層→只收「看著它從開始走到下一層」的完整用時。</summary>
    public Dictionary<int, FloorTimeStat> Floors { get; set; } = new();
}

public sealed class StatsFile
{
    public int Version { get; set; } = 1;
    public Dictionary<string, DungeonStats> Dungeons { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LegacyStats? Legacy { get; set; }
}

public sealed class LegacyStats
{
    public LegacyHoardFarmStats? HoardFarm { get; set; }
}

/// <summary>
/// 舊 HoardFarm 的累計：趟數＝自動流程決定退出的次數，時間含趕路，口徑和本插件不同，只單獨顯示、不相加。null＝沒搬到。
/// </summary>
public sealed class LegacyHoardFarmStats
{
    public int? Runs { get; set; }
    public int? FoundHoards { get; set; }
    public int? Seconds { get; set; }

    [JsonIgnore]
    public bool HasAny => Runs != null || FoundHoards != null || Seconds != null;

    /// <summary>root＝HoardFarm.json 的內容。鍵不存在、不是整數或是負數，那一欄就是 null。</summary>
    public static LegacyHoardFarmStats Parse(JsonElement root)
    {
        int? Read(string name) =>
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) && i >= 0
                ? i
                : null;

        return new() { Runs = Read("OverallRuns"), FoundHoards = Read("OverallFoundHoards"), Seconds = Read("OverallTime") };
    }
}

public static class DungeonKeys
{
    public const string PotD = "PotD";
    public const string HoH = "HoH";
    public const string EO = "EO";
    public const string PT = "PT";

    public static readonly string[] All = [PotD, HoH, EO, PT];

    /// <summary>ContentId 區段與 <c>DeepDungeonContentInfo.ContentInfo</c> 一致；不在區段內回 null。</summary>
    public static string? FromContentId(int contentId) => contentId switch
    {
        >= 60001 and <= 60020 => PotD,
        >= 60021 and <= 60030 => HoH,
        >= 60031 and <= 60040 => EO,
        >= 60041 and <= 60050 => PT,
        _ => null,
    };

    public static string DisplayName(string key) => key switch
    {
        PotD => "死者宮殿",
        HoH => "天之御柱",
        EO => "正統優雷卡",
        PT => "巡禮道",
        _ => key,
    };
}

/// <summary>
/// 導演的副本剩餘時間欄位：看到它照實際時間倒數（連續兩次、每次間隔至少 3 秒、誤差 25%＋0.5 秒內）才採信。
/// 欄位位移或語意不對時只會停在「確認中」，不會把錯的數字畫出來。
/// </summary>
public sealed class CountdownValidator
{
    public enum Verdict { None, Confirmed, Mismatch, Lost }

    public const float MaxSeconds = 7200f;
    private const long CheckIntervalMs = 3000;
    private const int RequiredGood = 2;

    private float anchorValue;
    private long anchorMs = -1;
    private int good;

    public float Last { get; private set; }
    public bool InRange { get; private set; }
    public bool Confirmed => InRange && good >= RequiredGood;

    /// <summary>最近一次 <see cref="Verdict.Mismatch"/> 時的預期與實際倒數秒數（給診斷 log）。</summary>
    public (float Expected, float Actual) LastMismatch { get; private set; }

    public void Reset()
    {
        anchorMs = -1;
        good = 0;
        InRange = false;
        Last = 0;
    }

    public Verdict Sample(float value, long nowMs)
    {
        if (!float.IsFinite(value) || value <= 0 || value > MaxSeconds)
        {
            var was = Confirmed;
            Reset();
            return was ? Verdict.Lost : Verdict.None;
        }

        InRange = true;
        Last = value;
        if (anchorMs < 0)
        {
            anchorValue = value;
            anchorMs = nowMs;
            return Verdict.None;
        }

        var elapsedMs = nowMs - anchorMs;
        if (elapsedMs < CheckIntervalMs) return Verdict.None;

        var expected = elapsedMs / 1000f;
        var actual = anchorValue - value;
        anchorValue = value;
        anchorMs = nowMs;

        if (Math.Abs(actual - expected) <= expected * 0.25f + 0.5f)
        {
            good++;
            return good == RequiredGood ? Verdict.Confirmed : Verdict.None;
        }

        good = 0;
        LastMismatch = (expected, actual);
        return Verdict.Mismatch;
    }
}

public static class TimeEstimate
{
    /// <summary>
    /// 這一組從目前樓層到最後一層還要多久：各層用本機紀錄的平均；沒紀錄的層用「這一組有紀錄的層的平均」，
    /// 再沒有就用這次已走完的層的平均；全都沒有回 null（＝不知道）。目前樓層扣掉已經花的時間（不低於 0）。
    /// </summary>
    public static int? RemainingSeconds(int setStart, int currentFloor, int elapsedOnCurrent,
                                        IReadOnlyDictionary<int, FloorTimeStat>? history,
                                        IReadOnlyDictionary<int, int> runTimes)
    {
        var setEnd = setStart + 9;
        if (currentFloor < setStart || currentFloor > setEnd) return null;

        long sum = 0;
        var n = 0;
        if (history != null)
            for (var f = setStart; f <= setEnd; f++)
                if (history.TryGetValue(f, out var h) && h.Count > 0)
                {
                    sum += h.AverageSeconds;
                    n++;
                }

        if (n == 0)
            for (var f = setStart; f < currentFloor; f++)
                if (runTimes.TryGetValue(f, out var t) && t > 0)
                {
                    sum += t;
                    n++;
                }

        int? fallback = n == 0 ? null : (int)(sum / n);

        long total = 0;
        for (var f = currentFloor; f <= setEnd; f++)
        {
            int? floorSeconds = history != null && history.TryGetValue(f, out var h) && h.Count > 0
                                    ? h.AverageSeconds
                                    : fallback;
            if (floorSeconds == null) return null;

            var v = floorSeconds.Value;
            if (f == currentFloor) v = Math.Max(v - elapsedOnCurrent, 0);
            total += v;
        }

        return (int)Math.Min(total, int.MaxValue);
    }

    /// <summary>「分:秒」，超過 60 分鐘照樣累加分鐘（不像 TimeSpan 的 mm 會繞回 00）。</summary>
    public static string Clock(long seconds)
    {
        if (seconds < 0) seconds = 0;
        return $"{seconds / 60}:{seconds % 60:00}";
    }
}
