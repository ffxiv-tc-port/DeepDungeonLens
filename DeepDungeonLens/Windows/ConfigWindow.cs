using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using DeepDungeonLens.Data;
using DeepDungeonLens.Model;
using DeepDungeonLens.Service;
using DeepDungeonLens.util;
using TcUiKit;

namespace DeepDungeonLens.Windows;

public class ConfigWindow() : Window(Strings.ConfigWindow_Title, ImGuiWindowFlags.AlwaysAutoResize), IDisposable
{
    private readonly Configuration conf = Config;

    // 單項展開的說明只存記憶體；「顯示全部說明」才存設定。
    private readonly HashSet<string> expandedHelp = new(StringComparer.Ordinal);

    public void Dispose() { }

    public override void Draw()
    {
        LegacyRow();
        var showAllDescriptions = conf.ShowAllDescriptions;
        if (ImGui.Checkbox(Strings.ConfigWindow_ShowAllDescriptions, ref showAllDescriptions))
        {
            conf.ShowAllDescriptions = showAllDescriptions;
            Config.Save();
        }

        if (ImGui.BeginTabBar("MyTabBar", ImGuiTabBarFlags.None))
        {
            if (ImGui.BeginTabItem(Strings.ConfigWindow_Tab_General))
            {
                DrawGeneralTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem(Strings.ConfigWindow_Tab_ESPSettings))
            {
                DrawEspTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem(Strings.ConfigWindow_Tab_Chests))
            {
                DrawChestsTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("怪物資訊"))
            {
                DrawMobInfoTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("地圖"))
            {
                DrawRadarTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem(Strings.ConfigWindow_Tab_Extras))
            {
                DrawDebugTab();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }
    }

    private static void LegacyRow()
    {
        var line = LegacyGate.StatusLine();
        if (line == null) return;
        if (TcUi.Status(TcTone.Caution, line))
            TcUi.Tooltip("舊插件在線時，本插件對應的模組自動停用，避免重複顯示與同時開箱。\n在插件安裝器停用舊插件後，約 5 秒內自動恢復。");
    }

    private void DrawMobInfoTab()
    {
        var showMobInfo = conf.ShowMobInfo;
        if (ImGui.Checkbox("選取深層迷宮的敵人時顯示怪物資訊視窗", ref showMobInfo))
        {
            conf.ShowMobInfo = showMobInfo;
            Config.Save();
        }
        if (LegacyGate.DeepDungeonDexLoaded)
            TcUi.Status(TcTone.Caution, "（MonsterDex 在線，暫停）", true);

        var showGuide = !conf.HideFloorGuide;
        if (ImGui.Checkbox("顯示樓層指南", ref showGuide))
        {
            conf.HideFloorGuide = !showGuide;
            Config.Save();
        }
        TcUi.InfoMarker("每一層（頭目層除外）在怪物資訊視窗下方另開一個視窗，列出這一段樓層的重點。");

        var clickThrough = conf.MobInfoClickThrough;
        if (ImGui.Checkbox("視窗滑鼠穿透", ref clickThrough))
        {
            conf.MobInfoClickThrough = clickThrough;
            Config.Save();
        }
        TcUi.InfoMarker("開啟後無法用滑鼠移動視窗；要調位置先關掉。");

        var showId = conf.MobInfoShowId;
        if (ImGui.Checkbox("名稱後顯示怪物編號", ref showId))
        {
            conf.MobInfoShowId = showId;
            Config.Save();
        }

        var fontSize = conf.MobInfoFontSize;
        ImGui.SetNextItemWidth(TcUi.Px(150));
        if (ImGui.SliderInt("字級", ref fontSize, MobInfoWindow.MinFontSize, MobInfoWindow.MaxFontSize))
            conf.MobInfoFontSize = Math.Clamp(fontSize, MobInfoWindow.MinFontSize, MobInfoWindow.MaxFontSize);
        if (ImGui.IsItemDeactivatedAfterEdit())
            Config.Save();

        var opacity = conf.MobInfoOpacity;
        ImGui.SetNextItemWidth(TcUi.Px(150));
        if (ImGui.SliderFloat("背景不透明度", ref opacity, 0f, 1f, "%.2f"))
            conf.MobInfoOpacity = Math.Clamp(opacity, 0f, 1f);
        if (ImGui.IsItemDeactivatedAfterEdit())
            Config.Save();
    }

    private void DrawRadarTab()
    {
        var enableRadar = conf.EnableRadar;
        if (ImGui.Checkbox("啟用深宮地圖", ref enableRadar))
        {
            conf.EnableRadar = enableRadar;
            Config.Save();
        }
        TcUi.InfoMarker("另開一個視窗畫這一層的房間格地圖：寶箱、埋藏的寶藏、敵人位置與走過的路（改寫自 BossmodReborn 深層迷宮自動化的小地圖）。\n\nBossmodReborn 的深層迷宮自動化預設也會畫同一張小地圖，兩邊都開會重複顯示；要用這裡的，可以在 BossmodReborn 那邊關掉「啟用小地圖」。");
        var minimapPlayerPosition = conf.MinimapPlayerPosition;
        if (ImGui.Checkbox("在小地圖上顯示自己的確切位置", ref minimapPlayerPosition))
        {
            conf.MinimapPlayerPosition = minimapPlayerPosition;
            Config.Save();
        }
        TcUi.InfoMarker("把自己的箭頭畫在房間裡實際站的位置、朝向面對的方向，而不是固定在房間格子正中央。與寶箱標記用同一套定位。\n\n需要這一層的內建房間座標對得上；對不上時箭頭會回到所在房間的正中央。");
        var markerScale = conf.MinimapPlayerMarkerScale;
        ImGui.SetNextItemWidth(TcUi.Px(150));
        if (ImGui.SliderFloat("玩家標記大小", ref markerScale, 0.4f, 1.5f, "%.2f"))
            conf.MinimapPlayerMarkerScale = Math.Clamp(markerScale, 0.4f, 1.5f);
        if (ImGui.IsItemDeactivatedAfterEdit())
            Config.Save();
        TcUi.InfoMarker("小地圖上標示自己位置的箭頭大小，以原始大小為 1。箭頭原始寬度是 64 像素、格子只有 88 像素，會蓋住自己所在的那一間；覺得它擋到寶箱圖示就調小。");
        var minimapShowMobs = conf.MinimapShowMobs;
        if (ImGui.Checkbox("在小地圖上標出敵人的位置", ref minimapShowMobs))
        {
            conf.MinimapShowMobs = minimapShowMobs;
            Config.Save();
        }
        TcUi.InfoMarker("你周圍已載入的每一隻敵人都畫成一個點，位置就是牠在房間裡的位置。顏色代表牠怎麼發現你：橘色＝視覺型（短線是牠面向的方向）、紅色＝接近型、洋紅＝聽覺型、灰色＝資料表裡查不到。白圈＝已經在戰鬥中；粗白圈＝目標是你。顏色較淡的點在所屬房間的格子外，地圖上的位置只是大概。滑鼠移到點上會顯示名稱。\n\n只畫得出你周圍已載入的敵人，所以地圖上沒有點的房間不一定已經清空。需要這一層的房間座標對得上。");
        var minimapShowRoomEnemies = conf.MinimapShowRoomEnemies;
        if (ImGui.Checkbox("在小地圖上顯示各房間的敵人數量", ref minimapShowRoomEnemies))
        {
            conf.MinimapShowRoomEnemies = minimapShowRoomEnemies;
            Config.Save();
        }
        TcUi.InfoMarker("在每個目前偵測到敵人的房間角落寫上一個小小的數量。主要用途是在下一層傳送點尚未解鎖時尋找剩下的幾隻怪——尚未解鎖期間數字會比較醒目，解鎖後則淡化。\n\n請注意：對任何插件而言，只有你周圍已載入的敵人才存在，所以沒有數字的房間並不代表已經清空，也可能只是距離太遠。因此本功能絕不會把任何房間標示為已清空。");
        var minimapShowHoard = conf.MinimapShowHoard;
        if (ImGui.Checkbox("顯示埋藏的寶藏", ref minimapShowHoard))
        {
            conf.MinimapShowHoard = minimapShowHoard;
            Config.Save();
        }
        TcUi.InfoMarker("在深宮地圖上標出埋藏的寶藏（世界地面上的標記是「疊加層」分頁的設定）。\n\n埋著的寶藏在「魔陶器：感知寶藏」把它照出來之前，遊戲裡是完全看不見的，沒有標記就無從走過去。標記的來源是遊戲自己放在該處的事件物件，不做任何推測、也不使用任何位置資料庫；因此遊戲沒有放那個物件時，結果是「什麼都不畫」而不是畫錯地方。\n\n純顯示：不會移動你，也不會開啟任何東西。寶藏被挖出來之後標記就會消失。");
        var minimapExploredTrail = conf.MinimapExploredTrail;
        if (ImGui.Checkbox("畫出這一層走過的地方", ref minimapExploredTrail))
        {
            conf.MinimapExploredTrail = minimapExploredTrail;
            Config.Save();
        }
        TcUi.InfoMarker("把這一層走過的路畫成一條細綠線，並把路線周圍稍微調亮，大致呈現這一層已經看過的部分。每換一層就清空，不會存檔。\n\n這是依你自己走過的路推出來的，不是真正的牆壁：超出房間格子的通道會被擠在那一格的邊上。");
        var minimapRadar = conf.MinimapRadar;
        if (ImGui.Checkbox("雷達模式：以自己為中心放大小地圖", ref minimapRadar))
        {
            conf.MinimapRadar = minimapRadar;
            Config.Save();
        }
        var radarRooms = conf.MinimapRadarRooms;
        ImGui.SetNextItemWidth(TcUi.Px(150));
        if (ImGui.SliderFloat("雷達模式：橫向顯示幾格房間", ref radarRooms, 2f, 5f, "%.1f"))
            conf.MinimapRadarRooms = Math.Clamp(radarRooms, 2f, 5f);
        if (ImGui.IsItemDeactivatedAfterEdit())
            Config.Save();
        TcUi.InfoMarker("雷達畫面橫向放得下幾格房間。3＝自己所在的房間加上相鄰的房間；5＝與整張地圖同比例。");
    }

    private void DrawImportSection()
    {
        ImGui.TextUnformatted("從舊插件匯入設定");
        TcUi.InfoMarker("只讀舊插件的設定檔、不會改動它們；可重複匯入，每次都覆寫本插件對應的設定。\n" +
                        "NecroLens：疊加層、開箱與主視窗的全部設定。\nMonsterDex：怪物資訊視窗的穿透、編號、字級、不透明度與樓層指南開關。");
        if (ImGui.Button("匯入 NecroLens 設定"))
            LegacyImport.ImportNecroLens();
        ImGui.SameLine();
        if (ImGui.Button("匯入 MonsterDex 設定"))
            LegacyImport.ImportMonsterDex();
        var done = LegacyImport.MigratedSummary();
        if (done != null)
            TcUi.Status(TcTone.Unknown, done);
    }

    private void DrawDebugTab()
    {
        var showDebugInformation = conf.ShowDebugInformation;
        if (ImGui.Checkbox(Strings.ConfigWindow_ExtrasTab_ShowDebugInformation, ref showDebugInformation))
        {
            conf.ShowDebugInformation = showDebugInformation;
            Config.Save();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_ExtrasTab_ShowDebugInformation_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);
        
    }

    private void DrawChestsTab()
    {
        var openChests = conf.OpenChests;
        if (ImGui.Checkbox(Strings.ConfigWindow_ChestsTab_OpenChests, ref openChests))
        {
            conf.OpenChests = openChests;
            Config.Save();
        }

        ImGui.SameLine();
        ImGui.TextColored(Color.Red.ToV4(), Strings.ConfigWindow_ChestsTab_OpenChests_EXPERIMENTAL);
        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_ChestsTab_OpenChests_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);
        ImGui.Separator();
        ImGui.Spacing();
        ImGui.Text(Strings.ConfigWindow_ChestsTab_OpenFollowingChests);
        ImGui.Indent(15);

        var openBronzeCoffers = conf.OpenBronzeCoffers;
        if (ImGui.Checkbox(Strings.ConfigWindow_ChestsTab_OpenFollowingChests_Bronze, ref openBronzeCoffers))
        {
            conf.OpenBronzeCoffers = openBronzeCoffers;
            Config.Save();
        }

        ImGui.SameLine();
        var openSilverCoffers = conf.OpenSilverCoffers;
        if (ImGui.Checkbox(Strings.ConfigWindow_ChestsTab_OpenFollowingChests_Silver, ref openSilverCoffers))
        {
            conf.OpenSilverCoffers = openSilverCoffers;
            Config.Save();
        }

        ImGui.SameLine();
        var openGoldCoffers = conf.OpenGoldCoffers;
        if (ImGui.Checkbox(Strings.ConfigWindow_ChestsTab_OpenFollowingChests_Gold, ref openGoldCoffers))
        {
            conf.OpenGoldCoffers = openGoldCoffers;
            Config.Save();
        }

        ImGui.SameLine();
        var openHoards = conf.OpenHoards;
        if (ImGui.Checkbox(Strings.ConfigWindow_ChestsTab_OpenFollowingChests_Hoards, ref openHoards))
        {
            conf.OpenHoards = openHoards;
            Config.Save();
        }

        ImGui.Unindent(15);
        ImGui.Separator();
        ImGui.Spacing();

        var openUnsafeChests = conf.OpenUnsafeChests;
        if (ImGui.Checkbox(Strings.ConfigWindow_ChestsTab_OpenUnsafeChests, ref openUnsafeChests))
        {
            conf.OpenUnsafeChests = openUnsafeChests;
            Config.Save();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_ChestsTab_OpenUnsafeChests_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);
    }

    private void DrawEspTab()
    {
        var playerDotColor = ImGui.ColorConvertU32ToFloat4(conf.PlayerDotColor).WithoutAlpha();
        if (ImGui.ColorEdit3("##playerDot", ref playerDotColor, ImGuiColorEditFlags.NoInputs))
            conf.PlayerDotColor = ImGui.ColorConvertFloat4ToU32(playerDotColor.WithAlpha(0.8f));
        if (ImGui.IsItemDeactivatedAfterEdit())
            conf.Save();

        ImGui.SameLine();

        var showPlayerDot = conf.ShowPlayerDot;
        if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_ShowPlayerDot, ref showPlayerDot))
        {
            conf.ShowPlayerDot = showPlayerDot;
            Config.Save();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_ESPTab_ShowPlayerDot_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);
        ImGui.Separator();
        ImGui.Spacing();

        var nameLabelScale = conf.NameLabelScale;
        ImGui.SetNextItemWidth(150);
        if (ImGui.SliderFloat(Strings.ConfigWindow_ESPTab_NameLabelScale, ref nameLabelScale,
                              ESPService.MinLabelScale, ESPService.MaxLabelScale, "%.2f"))
            conf.NameLabelScale = Math.Clamp(nameLabelScale, ESPService.MinLabelScale, ESPService.MaxLabelScale);
        // 拖動中不重建字型，放開才存檔並重建一次。
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            conf.Save();
            EspService.RebuildLabelFont();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_ESPTab_NameLabelScale_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.BeginGroup();
        var showMobViews = conf.ShowMobViews;
        if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_ShowAggroRange, ref showMobViews))
        {
            conf.ShowMobViews = showMobViews;
            Config.Save();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_ESPTab_ShowAggroRange_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);

        var normalAggroColor = ImGui.ColorConvertU32ToFloat4(conf.NormalAggroColor).WithoutAlpha();
        if (ImGui.ColorEdit3(Strings.ConfigWindow_ESPTab_ShowAggroRange_Proximity_and_Sight, ref normalAggroColor,
                             ImGuiColorEditFlags.NoInputs))
            conf.NormalAggroColor = ImGui.ColorConvertFloat4ToU32(normalAggroColor.WithAlpha(1f));
        if (ImGui.IsItemDeactivatedAfterEdit())
            conf.Save();

        ImGui.SameLine();
        var soundAggroColor = ImGui.ColorConvertU32ToFloat4(conf.SoundAggroColor).WithoutAlpha();
        if (ImGui.ColorEdit3(Strings.ConfigWindow_ESPTab_ShowAggroRange_Sound, ref soundAggroColor,
                             ImGuiColorEditFlags.NoInputs))
            conf.SoundAggroColor = ImGui.ColorConvertFloat4ToU32(soundAggroColor.WithAlpha(1f));
        if (ImGui.IsItemDeactivatedAfterEdit())
            conf.Save();

        ImGui.EndGroup();

        ImGui.SameLine();

        ImGui.BeginGroup();
        var showPatrolArrow = conf.ShowPatrolArrow;
        if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_ShowPatrolArrow, ref showPatrolArrow))
        {
            conf.ShowPatrolArrow = showPatrolArrow;
            Config.Save();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_ESPTab_ShowPatrolArrow_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);
        ImGui.EndGroup();

        ImGui.Separator();
        ImGui.Spacing();

        var showMobVulnerabilities = conf.ShowMobVulnerabilities;
        if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_ShowVulnerabilities, ref showMobVulnerabilities))
        {
            conf.ShowMobVulnerabilities = showMobVulnerabilities;
            Config.Save();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_ESPTab_ShowVulnerabilities_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);

        ImGui.Separator();
        ImGui.Spacing();

        var showCofferInteractionRange = conf.ShowCofferInteractionRange;
        if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_ShowCofferInteractionRange, ref showCofferInteractionRange))
        {
            conf.ShowCofferInteractionRange = showCofferInteractionRange;
            Config.Save();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_ESPTab_ShowCofferInteractionRange_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);

        ImGui.Separator();
        ImGui.Spacing();

        if (ImGui.CollapsingHeader(Strings.ConfigWindow_ESPTab_HighlightObjects))
        {
            ImGui.Indent(15);
            var highlightCoffers = conf.HighlightCoffers;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightObjects_TreasureChests, ref highlightCoffers))
            {
                conf.HighlightCoffers = highlightCoffers;
                Config.Save();
            }

            var passageColor = ImGui.ColorConvertU32ToFloat4(conf.PassageColor).WithoutAlpha();
            if (ImGui.ColorEdit3("##passage", ref passageColor, ImGuiColorEditFlags.NoInputs))
                conf.PassageColor = ImGui.ColorConvertFloat4ToU32(passageColor.WithAlpha(1f));
            if (ImGui.IsItemDeactivatedAfterEdit())
                conf.Save();

            ImGui.SameLine();
            var highlightPassage = conf.HighlightPassage;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightObjects_Passage, ref highlightPassage))
            {
                conf.HighlightPassage = highlightPassage;
                Config.Save();
            }

            var votifeColor = ImGui.ColorConvertU32ToFloat4(conf.VotifeColor).WithoutAlpha();
            if (ImGui.ColorEdit3("##votife", ref votifeColor, ImGuiColorEditFlags.NoInputs))
                conf.VotifeColor = ImGui.ColorConvertFloat4ToU32(votifeColor.WithAlpha(1f));
            if (ImGui.IsItemDeactivatedAfterEdit())
                Config.Save();
            ImGui.SameLine();

            var highlightVotife = conf.ShowVotife;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightObjects_Votife, ref highlightVotife))
            {
                conf.ShowVotife = highlightVotife;
                Config.Save();
            }

            // 以下四項的介面開關:陷阱與擬態怪寶箱和 PalacePal 的顯示重疊(它有歷史記錄資料庫),
            // 有開關才能把這兩項讓給 PalacePal。
            var showTraps = conf.ShowTraps;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightObjects_Traps, ref showTraps))
            {
                conf.ShowTraps = showTraps;
                Config.Save();
            }

            var showMimicCoffer = conf.ShowMimicCoffer;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightObjects_MimicCoffer, ref showMimicCoffer))
            {
                conf.ShowMimicCoffer = showMimicCoffer;
                Config.Save();
            }

            var showPossibleMimicChests = conf.ShowPossibleMimicChests;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightObjects_PossibleMimicChests, ref showPossibleMimicChests))
            {
                conf.ShowPossibleMimicChests = showPossibleMimicChests;
                Config.Save();
            }

            ImGui.Indent(15);
            TcUi.FoldText(Strings.ConfigWindow_ESPTab_HighlightObjects_PossibleMimicChests_Details, expandedHelp, conf.ShowAllDescriptions);
            ImGui.Unindent(15);

            var showPassageName = conf.ShowPassage;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightObjects_PassageName, ref showPassageName))
            {
                conf.ShowPassage = showPassageName;
                Config.Save();
            }

            var showReturn = conf.ShowReturn;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightObjects_Return, ref showReturn))
            {
                conf.ShowReturn = showReturn;
                Config.Save();
            }

            ImGui.Unindent(15);
        }

        ImGui.Separator();
        ImGui.Spacing();
        if (ImGui.CollapsingHeader(Strings.ConfigWindow_ESPTab_HighlightTreasureChests))
        {
            ImGui.Indent(15);

            var bronzeCofferColor = ImGui.ColorConvertU32ToFloat4(conf.BronzeCofferColor).WithoutAlpha();
            if (ImGui.ColorEdit3("##bronzeCoffer", ref bronzeCofferColor, ImGuiColorEditFlags.NoInputs))
                conf.BronzeCofferColor = ImGui.ColorConvertFloat4ToU32(bronzeCofferColor.WithAlpha(1f));
            if (ImGui.IsItemDeactivatedAfterEdit())
                conf.Save();

            ImGui.SameLine();
            var showBronzeCoffers = conf.ShowBronzeCoffers;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightTreasureChests_Bronze, ref showBronzeCoffers))
            {
                conf.ShowBronzeCoffers = showBronzeCoffers;
                Config.Save();
            }

            var silverCofferColor = ImGui.ColorConvertU32ToFloat4(conf.SilverCofferColor).WithoutAlpha();
            if (ImGui.ColorEdit3("##silverCoffer", ref silverCofferColor, ImGuiColorEditFlags.NoInputs))
                conf.SilverCofferColor = ImGui.ColorConvertFloat4ToU32(silverCofferColor.WithAlpha(1f));
            if (ImGui.IsItemDeactivatedAfterEdit())
                conf.Save();

            ImGui.SameLine();
            var showSilverCoffers = conf.ShowSilverCoffers;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightTreasureChests_Silver, ref showSilverCoffers))
            {
                conf.ShowSilverCoffers = showSilverCoffers;
                Config.Save();
            }

            var goldCofferColor = ImGui.ColorConvertU32ToFloat4(conf.GoldCofferColor).WithoutAlpha();
            if (ImGui.ColorEdit3("##goldCoffer", ref goldCofferColor, ImGuiColorEditFlags.NoInputs))
                conf.GoldCofferColor = ImGui.ColorConvertFloat4ToU32(goldCofferColor.WithAlpha(1f));
            if (ImGui.IsItemDeactivatedAfterEdit())
                conf.Save();

            ImGui.SameLine();
            var showGoldCoffers = conf.ShowGoldCoffers;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightTreasureChests_Gold, ref showGoldCoffers))
            {
                conf.ShowGoldCoffers = showGoldCoffers;
                Config.Save();
            }

            var hoardColor = ImGui.ColorConvertU32ToFloat4(conf.HoardColor).WithoutAlpha();
            if (ImGui.ColorEdit3("##hoard", ref hoardColor, ImGuiColorEditFlags.NoInputs))
                conf.HoardColor = ImGui.ColorConvertFloat4ToU32(hoardColor.WithAlpha(1f));
            if (ImGui.IsItemDeactivatedAfterEdit())
                conf.Save();

            ImGui.SameLine();
            var showHoards = conf.ShowHoards;
            if (ImGui.Checkbox(Strings.ConfigWindow_ESPTab_HighlightTreasureChests_Hoards, ref showHoards))
            {
                conf.ShowHoards = showHoards;
                Config.Save();
            }

            ImGui.Unindent(15);
        }
    }


    private void DrawGeneralTab()
    {
        var autoOpen = conf.AutoOpenOnEnter;
        if (ImGui.Checkbox(Strings.ConfigWindow_GeneralTab_AutomaticallyOpen, ref autoOpen))
        {
            conf.AutoOpenOnEnter = autoOpen;
            Config.Save();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_GeneralTab_AutomaticallyOpen_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);
        ImGui.Separator();

        var enableEsp = conf.EnableESP;
        if (ImGui.Checkbox(Strings.ConfigWindow_GeneralTab_EnableOverlay, ref enableEsp))
        {
            conf.EnableESP = enableEsp;
            Config.Save();
        }

        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_GeneralTab_EnableOverlay_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);
        ImGui.Separator();

        var openChests = conf.OpenChests;
        if (ImGui.Checkbox(Strings.ConfigWindow_GeneralTab_OpenChests, ref openChests))
        {
            conf.OpenChests = openChests;
            Config.Save();
        }

        ImGui.SameLine();
        ImGui.TextColored(Color.Red.ToV4(), Strings.ConfigWindow_ChestsTab_OpenChests_EXPERIMENTAL);
        ImGui.Indent(15);
        TcUi.FoldText(Strings.ConfigWindow_GeneralTab_OpenChests_Details, expandedHelp, conf.ShowAllDescriptions);
        ImGui.Unindent(15);
        ImGui.Separator();

        DrawImportSection();
    }
}
