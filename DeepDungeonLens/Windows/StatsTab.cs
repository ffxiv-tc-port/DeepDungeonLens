using System;
using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using DeepDungeonLens.Model;
using TcUiKit;

namespace DeepDungeonLens.Windows;

/// <summary>設定視窗的「統計」分頁：探索統計、寶藏統計與每層用時。只顯示本機紀錄。</summary>
/// <remarks>比率、平均時間與成就剩餘時間的呈現改寫自 HoardFarm（MIT，Jukkales）。</remarks>
internal static class StatsTab
{
    // 按過「重設」、等使用者確認的深宮；換深宮或取消就清掉。
    private static string? resetKey;

    private static string? selectedKey;
    private static int selectedSetStart;

    private static readonly (string Label, string Tip, Func<StatCounters, long> Get)[] Rows =
    [
        ("擊殺", "這一層看過活著的敵人倒下就算一隻，含隊友打倒的。", c => c.Kills),
        ("開箱", "寶箱從場上消失前 10 秒內有玩家站在旁邊（5 米內）就算打開，含隊友開的、含變成擬態怪的；金寶箱回報「放回寶箱」也算。不含埋藏的寶藏。", c => c.Chests),
        ("魔陶器", "自己持有的魔陶器（含魔科學器）數量減少的次數。", c => c.Pomanders),
        ("魔石／複製體", "自己持有的魔石（天之御柱）或亞靈複製體（正統優雷卡）數量減少的次數。", c => c.Magicite),
        ("藥水", "背包裡的生者秘藥、天之秘藥、正統治療劑減少的數量（丟棄也會算進去）。", c => c.Potions),
        ("觸發陷阱", "系統訊息「觸發了◯◯陷阱」的次數，含隊友。", c => c.Traps),
        ("復活", "系統訊息「發動了復生的效果」與回歸石碑復活的次數，含隊友。", c => c.Revives),
        ("寶藏感知：有", "這一層似乎有寶藏（每層只記一次）。", c => c.HoardYes),
        ("寶藏感知：沒有", "這一層似乎沒有寶藏（每層只記一次）。", c => c.HoardNo),
        ("挖到寶藏", "系統訊息回報發現／獲得埋藏的寶藏（每層只記一次）。", c => c.HoardFound),
        ("走完的樓層", "看到換到下一層的次數。", c => c.FloorsCleared),
    ];

    public static void Draw(Configuration conf)
    {
        var showTimeBudget = conf.ShowTimeBudget;
        if (ImGui.Checkbox("主視窗顯示「剩餘／預估還需」", ref showTimeBudget))
        {
            conf.ShowTimeBudget = showTimeBudget;
            conf.Save();
        }

        TcUi.InfoMarker("剩餘＝遊戲的副本計時，確認它照實際時間倒數之後才顯示。\n" +
                        "預估還需＝用下面的每層用時紀錄推算這一組剩下的樓層要多久。");
        var showHoardHints = conf.ShowHoardHints;
        if (ImGui.Checkbox("主視窗顯示寶藏提示（魔石、準備）", ref showHoardHints))
        {
            conf.ShowHoardHints = showHoardHints;
            conf.Save();
        }

        TcUi.InfoMarker("建議先用哪一格魔石、本層不能用魔石的原因，以及感知寶藏、隱形、咒印解除有沒有備齊。\n只是提示，不會替你使用道具。");
        TcUi.Status(TcTone.Unknown, "統計只存在這台電腦，不會送到任何地方。");
        ImGui.Separator();

        selectedKey ??= RunStats.SessionKey ?? DungeonKeys.PotD;
        ImGui.SetNextItemWidth(TcUi.Px(160));
        if (ImGui.BeginCombo("深宮##statsDungeon", DungeonKeys.DisplayName(selectedKey)))
        {
            foreach (var key in DungeonKeys.All)
            {
                if (key == DungeonKeys.PT && RunStats.Get(key) == null) continue;
                if (ImGui.Selectable(DungeonKeys.DisplayName(key), key == selectedKey))
                {
                    selectedKey = key;
                    selectedSetStart = 0;
                    resetKey = null;
                }
            }

            ImGui.EndCombo();
        }

        var stats = RunStats.Get(selectedKey);
        var session = RunStats.SessionKey == selectedKey ? RunStats.Session : null;
        var login = RunStats.GetLogin(selectedKey);
        // 計數在換層時才收進時間；人還在這一層時把已經花的時間補上，平均才不會偏低。
        var live = DungeonService.Ready && RunStats.IsCurrent(selectedKey) ? DungeonService.SecondsOnFloor() : 0;
        DrawCounters(stats, session, login, live);
        DrawReset(selectedKey, stats);
        DrawLegacyHoardFarm();
        DrawAchievement(selectedKey, stats, live);
        ImGui.Spacing();
        DrawFloorTimes(stats);
    }

    private static void DrawCounters(DungeonStats? stats, StatCounters? session, StatCounters? login, int live)
    {
        if (!ImGui.BeginTable("##statsCounters", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingFixedFit))
            return;

        ImGui.TableSetupColumn("項目");
        ImGui.TableSetupColumn("本次進場");
        ImGui.TableSetupColumn("本次登入");
        ImGui.TableSetupColumn("累計");
        ImGui.TableHeadersRow();
        if (TcUi.Hovered())
            TcUi.Tooltip("本次進場＝這次進入深宮起算（同一個副本內換梯段不歸零）；本次登入＝登入角色起算（插件中途載入＝從載入起算）；累計＝這台電腦上所有紀錄。");

        foreach (var (label, tip, get) in Rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(label);
            TcUi.HoverTip(tip);
            ImGui.TableNextColumn();
            DrawNumber(session == null ? null : get(session));
            ImGui.TableNextColumn();
            DrawNumber(login == null ? null : get(login));
            ImGui.TableNextColumn();
            DrawNumber(stats == null ? null : get(stats.Total));
        }

        DerivedRow("有寶藏率", "感知說「有」的樓層 ÷ 感知過的樓層。還沒感知過就不顯示。",
                   c => HoardRules.HoardRate(c.HoardYes, c.HoardNo) is { } r ? $"{r * 100:0.#}%" : null);
        DerivedRow("平均每個寶藏", "深宮內時間 ÷ 挖到的寶藏數。還沒挖到過就不顯示。",
                   c => HoardRules.SecondsPerHoard(c.Seconds + live, c.HoardFound) is { } s ? LongClock(s) : null);
        DerivedRow("深宮內時間", "在深宮裡的時間（各層從進入到離開，含目前這一層）。", c => LongClock(c.Seconds + live));

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextUnformatted("最高樓層");
        ImGui.TableNextColumn();
        DrawText(null);
        ImGui.TableNextColumn();
        DrawText(null);
        ImGui.TableNextColumn();
        DrawText(stats == null || stats.BestFloor <= 0 ? null : $"{stats.BestFloor}");

        ImGui.EndTable();
        return;

        void DerivedRow(string label, string tip, Func<StatCounters, string?> get)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(label);
            TcUi.HoverTip(tip);
            ImGui.TableNextColumn();
            DrawText(session == null ? null : get(session));
            ImGui.TableNextColumn();
            DrawText(login == null ? null : get(login));
            ImGui.TableNextColumn();
            DrawText(stats == null ? null : get(stats.Total));
        }
    }

    private static void DrawReset(string key, DungeonStats? stats)
    {
        if (resetKey != key)
        {
            ImGui.BeginDisabled(stats == null);
            if (ImGui.Button("重設計數")) resetKey = key;
            ImGui.EndDisabled();
            TcUi.HoverTip($"把{DungeonKeys.DisplayName(key)}的累計與本次登入計數歸零（按下後要再確認一次）。\n每層用時、最高樓層與舊 HoardFarm 的數字保留。");
            return;
        }

        TcUi.Status(TcTone.Warning, $"{DungeonKeys.DisplayName(key)}的累計與本次登入計數會歸零，無法復原。");
        if (ImGui.Button("確定重設"))
        {
            RunStats.ResetCounters(key);
            resetKey = null;
        }

        ImGui.SameLine();
        if (ImGui.Button("取消")) resetKey = null;
    }

    private static void DrawLegacyHoardFarm()
    {
        if (RunStats.LegacyHoardFarm is not { } old) return;
        var average = HoardRules.SecondsPerHoard(old.Seconds ?? 0, old.FoundHoards ?? 0);
        ImGui.TextUnformatted($"舊 HoardFarm（自動流程）：趟數 {old.Runs?.ToString() ?? "?"}、找到 {old.FoundHoards?.ToString() ?? "?"}、" +
                              $"時間 {(old.Seconds is { } s ? LongClock(s) : "?")}（平均每個寶藏 {(average is { } a ? LongClock(a) : "?")}）");
        TcUi.HoverTip("從 HoardFarm 匯入的累計，不和上面的計數相加：它只在自動刷寶時計數，「趟」是決定退出的次數，時間含趕路。");
    }

    private static void DrawAchievement(string key, DungeonStats? stats, int live)
    {
        RunStats.Achievement.Poll();
        ImGui.TextUnformatted("成就「埋藏的寶藏」：");
        ImGui.SameLine(0, 0);
        if (RunStats.Achievement.Progress is not { } p)
        {
            ImGui.TextDisabled("不明");
            TcUi.HoverTip("還沒收到成就進度（打開這個分頁時會向伺服器查詢一次）。");
            return;
        }

        var average = stats == null ? null : HoardRules.SecondsPerHoard(stats.Total.Seconds + live, stats.Total.HoardFound);
        var remaining = HoardRules.AchievementRemaining(p.Current, p.Max, average);
        ImGui.TextUnformatted($"{p.Current} / {p.Max}" + remaining switch
        {
            0 => "（已達成）",
            { } s => $"，照目前平均還要約 {LongDuration(s)}",
            null => "，還沒有平均時間，無法估算還要多久",
        });
        TcUi.HoverTip($"剩餘個數 × {DungeonKeys.DisplayName(key)}的累計「平均每個寶藏」。各深宮挖到的都算進同一個成就。");
    }

    private static string LongDuration(long seconds) =>
        seconds >= 86400 ? $"{seconds / 86400} 天 {seconds % 86400 / 3600} 小時" : LongClock(seconds);

    private static void DrawFloorTimes(DungeonStats? stats)
    {
        ImGui.TextUnformatted("每層用時");
        TcUi.InfoMarker("只收「看著它從開始走到下一層」的完整用時（插件中途載入的那一層、沒走完就離開的那一層不算）。\n" +
                        "首領層只有在同一個副本內接著進下一組時才收得到。");

        var sets = new List<int>();
        if (stats != null)
            foreach (var floor in stats.Floors.Keys)
            {
                var start = (floor - 1) / 10 * 10 + 1;
                if (!sets.Contains(start)) sets.Add(start);
            }

        if (sets.Count == 0)
        {
            TcUi.Status(TcTone.Unknown, "還沒有紀錄。");
            return;
        }

        sets.Sort();
        if (!sets.Contains(selectedSetStart)) selectedSetStart = sets[0];

        ImGui.SetNextItemWidth(TcUi.Px(160));
        if (ImGui.BeginCombo("組別##statsSet", $"{selectedSetStart}～{selectedSetStart + 9} 層"))
        {
            foreach (var start in sets)
                if (ImGui.Selectable($"{start}～{start + 9} 層", start == selectedSetStart))
                    selectedSetStart = start;
            ImGui.EndCombo();
        }

        if (!ImGui.BeginTable("##statsFloors", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingFixedFit))
            return;

        ImGui.TableSetupColumn("樓層");
        ImGui.TableSetupColumn("次數");
        ImGui.TableSetupColumn("最佳");
        ImGui.TableSetupColumn("平均");
        ImGui.TableSetupColumn("上次");
        ImGui.TableHeadersRow();

        for (var floor = selectedSetStart; floor < selectedSetStart + 10; floor++)
        {
            stats!.Floors.TryGetValue(floor, out var stat);
            var known = stat is { Count: > 0 };
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{floor}");
            ImGui.TableNextColumn();
            DrawText(known ? $"{stat!.Count}" : null);
            ImGui.TableNextColumn();
            DrawText(known ? TimeEstimate.Clock(stat!.BestSeconds) : null);
            ImGui.TableNextColumn();
            DrawText(known ? TimeEstimate.Clock(stat!.AverageSeconds) : null);
            ImGui.TableNextColumn();
            DrawText(known ? TimeEstimate.Clock(stat!.LastSeconds) : null);
        }

        ImGui.EndTable();
    }

    private static void DrawNumber(long? value) => DrawText(value?.ToString());

    // 沒有紀錄畫灰色「—」，和真的 0 分開。
    private static void DrawText(string? text)
    {
        if (text == null) ImGui.TextDisabled("—");
        else ImGui.TextUnformatted(text);
    }

    private static string LongClock(long seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}:{seconds % 3600 / 60:00}:{seconds % 60:00}" : TimeEstimate.Clock(seconds);
}
