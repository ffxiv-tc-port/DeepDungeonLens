using System;
using System.Drawing;
using System.Linq;
using System.Numerics;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using DeepDungeonLens.Data;
using DeepDungeonLens.Model;
using DeepDungeonLens.util;
using TcUiKit;

namespace DeepDungeonLens.Windows;

public class MainWindow : Window, IDisposable
{
    public MainWindow() : base("DeepDungeonLens###DeepDungeonLensMain",
                               ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
                               ImGuiWindowFlags.NoCollapse |
                               ImGuiWindowFlags.NoFocusOnAppearing)
    {
        RespectCloseHotkey = false;
    }

    public void Dispose() { }

    private float sizeFontScale = -1f;
    private float sizeExtra;
    private bool sizeWide;

    // Dalamud 會把大小限制再乘 GlobalScale；這裡只補「字型比出廠字級大」的那一段，否則字放大時下半部被裁掉。
    // 剩餘時間與寶藏提示每多一列，高度加一行。
    public override void PreDraw()
    {
        var fontScale = ImGui.GetFontSize() / 16f / ImGuiHelpers.GlobalScale;
        var lines = Config.ShowTimeBudget ? 1 : 0;
        var wideHints = Config.ShowHoardHints && DungeonService.GetHoardHint().HasStones;
        if (Config.ShowHoardHints) lines += wideHints ? 2 : 1;
        var extra = lines * 22f;
        if (Math.Abs(fontScale - sizeFontScale) < 0.001f && extra == sizeExtra && wideHints == sizeWide) return;

        sizeFontScale = fontScale;
        sizeExtra = extra;
        sizeWide = wideHints;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(wideHints ? 430 : 370, 280 + extra) * fontScale,
            MaximumSize = new Vector2(640, 300 + extra) * fontScale
        };
    }

    /// <summary>寫死的像素量依字級縮放（16＝Dalamud 出廠字級；GetFontSize 已含 GlobalScale）。</summary>
    private static float S(float px) => px * ImGui.GetFontSize() / 16f;

    private static void HelpMarker(String desc)
    {
        TcUi.InfoMarker(desc, sameLine: false);
    }

    private static String FormatTime(int seconds)
    {
        return TimeSpan.FromSeconds(seconds).ToString(@"mm\:ss");
    }

    // 樓層與重生倒數的字串只在數值或格式字串（換語言）變了才重組；結果與每幀 string.Format 相同。
    private string? floorFormat, floorText, respawnFormat, respawnText;
    private int floorValue, respawnSeconds;

    private string FloorText(int floor)
    {
        var format = Strings.MainWindow_Floor;
        if (floorText == null || floor != floorValue || format != floorFormat)
        {
            floorText = string.Format(format, floor);
            floorValue = floor;
            floorFormat = format;
        }

        return floorText;
    }

    private string RespawnText(int seconds)
    {
        var format = Strings.MainWindow_Respawns;
        if (respawnText == null || seconds != respawnSeconds || format != respawnFormat)
        {
            respawnText = string.Format(format, FormatTime(seconds));
            respawnSeconds = seconds;
            respawnFormat = format;
        }

        return respawnText;
    }

    public override bool DrawConditions()
    {
        return DeepDungeonUtil.InDeepDungeon && DungeonService.Ready;
    }

    private void DrawTrapStatus()
    {
        var status = DungeonService.FloorDetails.TrapStatus();

        ImGui.Text(Strings.MainWindow_TrapStatus_Title);
        ImGui.SameLine();

        switch (status)
        {
            case DeepDungeonTrapStatus.Active:
                ImGui.TextColored(Color.Red.ToV4(), Strings.MainWindow_TrapStatus_Active);
                break;
            case DeepDungeonTrapStatus.Visible:
                ImGui.TextColored(Color.Yellow.ToV4(), Strings.MainWindow_TrapStatus_Visible);
                break;
            case DeepDungeonTrapStatus.Inactive:
                ImGui.TextColored(Color.Green.ToV4(), Strings.MainWindow_TrapStatus_Inactive);
                break;
        }
    }

    private void DrawPassageStatus()
    {
        var progress = DungeonService.FloorDetails.PassageProgress();
        ImGui.Text(Strings.MainWindow_PassageStatus_Title);
        ImGui.SameLine();
        if (progress == 100)
            ImGui.TextColored(Color.Green.ToV4(), Strings.MainWindow_PassageStatus_Open);
        else
        {
            ImGui.TextColored(Color.Red.ToV4(), Strings.MainWindow_PassageStatus_Closed);

            if (progress > 0)
            {
                ImGui.SameLine();
                // ImGui.Text($"({progress}% - approx {DeepDungeonService.RemainingKills()} kills left)");
                ImGui.Text($"({progress}%)");
            }
        }
    }

    // 未知要在列上看得見：沒收到系統訊息前畫灰色「?」，不當成「沒有」。
    private static void DrawHoardStatus()
    {
        ImGui.Text("寶藏：");
        ImGui.SameLine();
        var hoard = DungeonService.FloorDetails.HoardOnFloor;
        if (hoard == null)
            ImGui.TextDisabled("?");
        else if (hoard.Value)
            ImGui.TextColored(Color.Yellow.ToV4(), "有");
        else
            ImGui.TextColored(Color.DimGray.ToV4(), "沒有");
        TcUi.HoverTip("依這一層的系統訊息「這一層似乎有／沒有寶藏」判斷（使用能感應寶藏的魔陶器後才會出現）。\n? ＝這一層還沒收到該訊息。");
    }

    private const string StoneTip =
        "找寶藏時的魔石順序：先用奧汀以外的，奧汀留到最後。\n" +
        "看到寶藏時先放魔石，約等 6 秒、召喚打完再走過去。\n" +
        "只是提示，插件不會替你使用。? ＝讀不到。";

    private const string PrepTip =
        "備齊＝有感知寶藏，而且有隱形，或同時有咒印解除與能用的魔石。\n" +
        "「已用」＝這一層已經生效。? ＝讀不到，不代表沒有。\n" +
        "感知到有寶藏、但從起點看不到時：求效率就到處找；求安全就不找、直接離開這一層，但會錯過不少。";

    // 讀不到一律畫灰色「?」，不當成沒有。
    private static void DrawHoardHints()
    {
        var hint = DungeonService.GetHoardHint();
        if (hint.HasStones)
        {
            ImGui.Text("魔石：");
            ImGui.SameLine(0, 0);
            switch (hint.Stone.Verdict)
            {
                case StoneVerdict.Use:
                    ImGui.Text($"建議用第 {hint.Stone.Slot + 1} 格（{hint.StoneName ?? "?"}）");
                    break;
                case StoneVerdict.BossFloor:
                    ImGui.TextDisabled($"第 {hint.Floor} 層是頭目層，沒有寶藏要找");
                    break;
                case StoneVerdict.StoneBanned:
                    TcUi.Status(TcTone.Warning, "本層禁用魔石");
                    break;
                case StoneVerdict.ItemsBanned:
                    TcUi.Status(TcTone.Warning, "本層禁止使用道具");
                    break;
                case StoneVerdict.NoneHeld:
                    TcUi.Status(TcTone.Caution, "身上沒有魔石");
                    break;
                default:
                    ImGui.TextDisabled("?");
                    break;
            }

            TcUi.HoverTip(StoneTip);
        }

        ImGui.Text("準備：");
        TcUi.HoverTip(PrepTip);
        ImGui.SameLine(0, 0);
        if (hint.ItemsBanned == true)
        {
            TcUi.Status(TcTone.Warning, "本層禁止使用道具");
            ImGui.SameLine();
        }
        else if (hint.HasStones && hint.Stone.Verdict != StoneVerdict.BossFloor)
        {
            if (hint.Prepared == null) ImGui.TextDisabled("?");
            else if (hint.Prepared.Value) TcUi.Status(TcTone.Ok, "備齊");
            else TcUi.Status(TcTone.Caution, "還沒備齊");
            TcUi.HoverTip(PrepTip);
            ImGui.SameLine();
        }

        DrawPrep("感知", hint.Intuition);
        ImGui.SameLine();
        if (hint.HasStones)
        {
            DrawPrep("隱形", hint.Concealment);
            ImGui.SameLine();
        }

        DrawPrep("咒印解除", hint.Safety);
    }

    private static void DrawPrep(string name, PrepState state)
    {
        ImGui.Text(name);
        ImGui.SameLine(0, S(3));
        switch (state)
        {
            case PrepState.Held: TcUi.Status(TcTone.Ok, "有"); break;
            case PrepState.Active: TcUi.Status(TcTone.Ok, "已用"); break;
            case PrepState.Missing: TcUi.Status(TcTone.Caution, "沒有"); break;
            default: ImGui.TextDisabled("?"); break;
        }

        TcUi.HoverTip(PrepTip);
    }

    // 內插直接寫進 ImU8String 的緩衝，不另配字串；格式與 ToString("000:")／FormatTime 相同。
    private static void DrawTimeSetLine(int floor, int time, DungeonStats? history)
    {
        ImGui.Text($"{floor:000:}");
        ImGui.SameLine();
        var color = time <= 0 ? Color.DimGray.ToV4() : Color.White.ToV4();
        ImGui.TextColored(DungeonService.FloorDetails.CurrentFloor == floor ? Color.Yellow.ToV4() : color,
                          $@"{TimeSpan.FromSeconds(time):mm\:ss}");
        if (!TcUi.Hovered()) return;

        if (history != null && history.Floors.TryGetValue(floor, out var stat) && stat.Count > 0)
            TcUi.Tooltip($"本機紀錄 {stat.Count} 次：最佳 {TimeEstimate.Clock(stat.BestSeconds)}、" +
                         $"平均 {TimeEstimate.Clock(stat.AverageSeconds)}、上次 {TimeEstimate.Clock(stat.LastSeconds)}");
        else
            TcUi.Tooltip("本機還沒有這一層的完整用時紀錄（要看著它從開始走到下一層才算）。");
    }

    private static DungeonStats? CurrentHistory()
    {
        var key = DungeonKeys.FromContentId(DungeonService.CurrentContentId);
        return key == null ? null : RunStats.Get(key);
    }

    // 剩餘時間未採信、預估缺資料時都畫灰色「?」，不畫成 0。
    private static void DrawTimeBudget()
    {
        var timer = DungeonService.DutyTimer;
        ImGui.Text("剩餘：");
        ImGui.SameLine(0, 0);
        int? remaining = timer.Confirmed ? (int)timer.Last : null;
        if (remaining != null)
            ImGui.Text($"{remaining.Value / 60}:{remaining.Value % 60:00}");
        else
            ImGui.TextDisabled("?");
        TcUi.HoverTip(timer.Confirmed
                          ? "這一組的副本剩餘時間（讀遊戲的副本計時）。"
                          : timer.InRange
                              ? "正在確認遊戲的副本計時有沒有照實際時間倒數，確認前不顯示。"
                              : "讀不到遊戲的副本計時。");

        ImGui.SameLine();
        ImGui.Text("預估還需：");
        ImGui.SameLine(0, 0);
        var info = DungeonService.FloorSetInfo;
        var floor = DungeonService.FloorDetails;
        int? estimate = info == null
                            ? null
                            : TimeEstimate.RemainingSeconds(info.StartFloor, floor.CurrentFloor,
                                                            (int)(DateTime.Now - floor.FloorStartTime).TotalSeconds,
                                                            CurrentHistory()?.Floors, DungeonService.FloorTimes);
        if (estimate == null)
            ImGui.TextDisabled("?");
        else
            ImGui.TextColored(remaining != null && estimate.Value > remaining.Value ? Color.Red.ToV4() : Color.White.ToV4(),
                              $"{estimate.Value / 60}:{estimate.Value % 60:00}");
        TcUi.HoverTip("走完這一組剩下的樓層大約還要多久：各層用本機紀錄的平均用時，沒紀錄的層用這一組其他層的平均補。\n" +
                      "比剩餘時間長時顯示紅色。? ＝還沒有任何可參考的紀錄。");
    }

    private void DrawTimeSet()
    {
        ImGui.BeginGroup();
        ImGui.Text(Strings.MainWindow_TimeSet_Title);

        // 前 5 筆一欄、第 6～10 筆一欄（與 Take(5)／Skip(5).Take(5) 同序）。
        var history = CurrentHistory();
        ImGui.BeginGroup();
        var index = 0;
        foreach (var floor in DungeonService.FloorTimes)
        {
            if (index >= 5) break;
            DrawTimeSetLine(floor.Key, floor.Value, history);
            index++;
        }

        ImGui.EndGroup();
        ImGui.SameLine(S(100));

        ImGui.BeginGroup();
        index = 0;
        foreach (var floor in DungeonService.FloorTimes)
        {
            if (index >= 10) break;
            if (index >= 5) DrawTimeSetLine(floor.Key, floor.Value, history);
            index++;
        }

        ImGui.EndGroup();

        ImGui.EndGroup();
    }

    private void DrawNextFloorMark()
    {
        ImGui.SameLine();
        ImGui.TextColored(Color.Green.ToV4(), "(+)");
        TcUi.HoverTip(Strings.MainWindow_NextFloorMark_ActiveNextFloor);
    }

    private void DrawCurrentFloorEffects()
    {
        var effects = DungeonService.FloorDetails;
        var colorWhite = Color.White.ToV4();
        var colorGrey = Color.DimGray.ToV4();
        ImGui.BeginGroup();
        ImGui.Text(Strings.MainWindow_CurrentFloorEffects_Title);
        ImGui.Indent(S(15));
        // 魔科學器變體已在 FloorDetails.OnPomanderUsed 換回基本值，這裡只認基本值。
        ImGui.TextColored(effects.HasFloorEffect(Pomander.Affluence) ? colorWhite : colorGrey,
                          Strings.MainWindow_CurrentFloorEffects_Affluence);
        if (DungeonService.FloorDetails.IsNextFloorWith(Pomander.Affluence))
            DrawNextFloorMark();

        ImGui.TextColored(effects.HasFloorEffect(Pomander.Flight) ? colorWhite : colorGrey,
                          Strings.MainWindow_CurrentFloorEffects_Flight);
        if (DungeonService.FloorDetails.IsNextFloorWith(Pomander.Flight))
            DrawNextFloorMark();

        ImGui.TextColored(effects.HasFloorEffect(Pomander.Alteration) ? colorWhite : colorGrey,
                          Strings.MainWindow_CurrentFloorEffects_Alteration);
        if (DungeonService.FloorDetails.IsNextFloorWith(Pomander.Alteration))
            DrawNextFloorMark();

        ImGui.TextColored(effects.HasFloorEffect(Pomander.Safety) ? colorWhite : colorGrey,
                          Strings.MainWindow_CurrentFloorEffects_Safety);
        ImGui.TextColored(effects.HasFloorEffect(Pomander.Sight) ? colorWhite : colorGrey,
                          Strings.MainWindow_CurrentFloorEffects_Sight);
        ImGui.TextColored(effects.HasFloorEffect(Pomander.Fortune) ? colorWhite : colorGrey,
                          Strings.MainWindow_CurrentFloorEffects_Fortune);
        ImGui.EndGroup();
    }

    public override void Draw()
    {
        ImGui.BeginGroup();
        ImGui.Text(FloorText(DungeonService.FloorDetails.CurrentFloor));

        if (DungeonService.FloorDetails.HasRespawn())
        {
            ImGui.SameLine(S(80));
            ImGui.Text(RespawnText(DungeonService.FloorDetails.TimeTillRespawn()));
        }

        ImGui.Spacing();
        DrawTrapStatus();
        DrawPassageStatus();
        DrawHoardStatus();
        if (Config.ShowTimeBudget) DrawTimeBudget();

        ImGui.EndGroup();
        ImGui.SameLine();
        ImGui.BeginGroup();

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetColumnWidth() - S(160));
        var showAggro = Config.ShowMobViews;
        if (ImGui.Checkbox(Strings.MainWindow_ShowAggro, ref showAggro))
        {
            Config.ShowMobViews = showAggro;
            Config.Save();
        }

        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetColumnWidth() - S(20));
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Cog)) Plugin.ShowConfigWindow();

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetColumnWidth() - S(160));
        var openChests = Config.OpenChests;
        if (ImGui.Checkbox(Strings.MainWindow_OpenChests, ref openChests))
        {
            Config.OpenChests = openChests;
            Config.Save();
        }

        ImGui.SameLine();
        HelpMarker(Strings.MainWindow_OpenChests_Help);

        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetColumnWidth() - S(20));
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Toolbox)) DungeonService.TryNearestOpenChest();
        TcUi.HoverTip(Strings.MainWindow_OpenChestButton_Help);

        ImGui.EndGroup();

        if (Config.ShowHoardHints) DrawHoardHints();
        ImGui.Separator();
        DrawTimeSet();
        ImGui.SameLine();
        DrawCurrentFloorEffects();
    }
}
