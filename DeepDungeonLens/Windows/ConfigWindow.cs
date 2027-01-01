using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using DeepDungeonLens.Data;
using DeepDungeonLens.Locations;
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

    // 「測試連線」在背景跑；結果只由背景寫一次、繪製執行緒讀。
    private volatile string? connectionTestResult;
    private volatile bool connectionTestRunning;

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

            if (ImGui.BeginTabItem("陷阱與寶藏"))
            {
                DrawLocationsTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("統計"))
            {
                StatsTab.Draw(conf);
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
        TcUi.InfoMarker("另開一個視窗畫這一層的地圖：寶箱、埋藏的寶藏、敵人位置與走過的路；有地形資料的樓層畫出真實的牆與通道，沒有的畫房間格（改寫自 BossmodReborn 深層迷宮自動化的小地圖）。\n\nBossmodReborn 的深層迷宮自動化預設也會畫同一張小地圖，兩邊都開會重複顯示；要用這裡的，可以在 BossmodReborn 那邊關掉「啟用小地圖」。");
        var minimapPlayerPosition = conf.MinimapPlayerPosition;
        if (ImGui.Checkbox("在小地圖上顯示自己的確切位置", ref minimapPlayerPosition))
        {
            conf.MinimapPlayerPosition = minimapPlayerPosition;
            Config.Save();
        }
        TcUi.InfoMarker("把自己的箭頭畫在房間裡實際站的位置、朝向面對的方向，而不是固定在房間格子正中央。與寶箱標記用同一套定位。\n\n需要這一層的內建房間座標對得上；對不上時箭頭會回到所在房間的正中央。\n\n只影響房間格畫法：雷達畫真實地形時，箭頭一律在實際位置。");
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
        Toggle("在小地圖上標出陷阱與寶藏的位置", () => conf.MinimapShowLocations, v => conf.MinimapShowLocations = v);
        TcUi.InfoMarker("把「陷阱與寶藏」分頁的位置畫成小圓圈：淡色＝可能位置、實色＝你自己確認過的；顏色與隱藏規則照該分頁的設定。只畫落在這一層房間裡的點，需要這一層的房間座標對得上；PalacePal 在線時不畫。");
        Toggle("雷達模式：畫出真實的牆與通道", () => conf.MinimapRadar, v => conf.MinimapRadar = v);
        TcUi.InfoMarker("有地形資料的樓層，畫出真實的牆與通道（亮線＝牆、灰色＝可以走、深色＝擋住），而且只畫這一層實際存在的通道；自己、敵人、寶箱、寶藏、陷阱與石塚都畫在實際位置。還沒找到位置的寶箱、各房間敵人數、還沒看過的石塚（淡色）畫在房間中心附近。\n\n沒有地形資料的樓層（死者宮殿 141～150 層、171～200 層、巡禮道）退回以自己為中心的房間格，並在地圖下方註明原因。\n\n需要這一層的房間座標對得上；對不上時顯示整張房間格地圖。");
        var radarView = (int)conf.MinimapRadarView;
        ImGui.SetNextItemWidth(TcUi.Px(150));
        if (ImGui.Combo("雷達模式：視角", ref radarView, "整層（固定）\0跟隨自己\0"))
        {
            conf.MinimapRadarView = (Radar.RadarViewMode)radarView;
            Config.Save();
        }
        TcUi.InfoMarker("只影響畫得出真實地形的樓層。整層：畫面固定、放得下這一層所有房間，自己的箭頭在上面移動。跟隨自己：以自己為中心，跟著移動。");
        var radarRooms = conf.MinimapRadarRooms;
        ImGui.SetNextItemWidth(TcUi.Px(150));
        if (ImGui.SliderFloat("雷達模式：橫向顯示幾格房間", ref radarRooms, 2f, 5f, "%.1f"))
            conf.MinimapRadarRooms = Math.Clamp(radarRooms, 2f, 5f);
        if (ImGui.IsItemDeactivatedAfterEdit())
            Config.Save();
        TcUi.InfoMarker("雷達畫面橫向放得下幾格房間。3＝自己所在的房間加上相鄰的房間；5＝與整張地圖同比例。\n\n視角選「整層」時，這是樓層很小時最多放大到幾格；樓層比這個大就縮到放得下整層。");
        Toggle("雷達模式：畫出敵人的感知範圍", () => conf.MinimapRadarDetection, v => conf.MinimapRadarDetection = v);
        TcUi.InfoMarker("只影響畫得出真實地形的樓層，而且要開著「在小地圖上標出敵人的位置」。還沒發現你的敵人，畫出會發現你的範圍：視覺型是面前的扇形（靠近身邊較寬），接近型與聽覺型是圓圈，顏色與敵人的點相同。已經在戰鬥中的不畫。");
        Toggle("雷達模式：只畫看過的地形", () => conf.MinimapRadarSeenOnly, v => conf.MinimapRadarSeenOnly = v);
        TcUi.InfoMarker("只影響畫得出真實地形的樓層。開著時只畫這一層走過的路 15 碼以內的地形，其餘留黑，走到才亮；每換一層清空，不會存檔。關掉就一次畫出整層。");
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
        if (ImGui.Button("匯入 PalacePal 設定與確認庫"))
            LegacyImport.ImportPalacePal();
        TcUi.InfoMarker("PalacePal：模式、陷阱與寶藏標記的顯示設定、Palantir 匿名帳號，並把它的我方確認庫（親眼確認過的陷阱與寶藏點）合併進來。只讀、不改 PalacePal 的檔案，PalacePal 移除後也能匯入。\n" +
                        "再按一次：上面那些設定會再被 PalacePal 的值蓋過；點只補上缺的，不會重複。");
        if (ImGui.Button("匯入 PalacePal 舊資料庫匯出檔"))
            LegacyImport.ImportPalacePalExport();
        TcUi.InfoMarker($"多數人不必按這顆：親眼確認過的點由上面的按鈕匯入，沒看過的下載點在線上模式進深宮時會重新下載。\n" +
                        $"只有想把 PalacePal 舊資料庫（palace-pal.data.sqlite3）裡看過、但沒確認的點也搬過來才需要。本插件讀不了 sqlite，要先在電腦上用 Python 工具 pp_sqlite_export.py 轉成 {LegacyImport.PalacePalExportFile}，放進 pluginConfigs 裡的 DeepDungeonLens 資料夾再按。\n" +
                        "再按一次不會重複加點。");
        if (ImGui.Button("匯入 HoardFarm 累計統計"))
            LegacyImport.ImportHoardFarm();
        TcUi.InfoMarker("只搬趟數、找到的寶藏數與時間三個累計數字，在「統計」分頁單獨一行顯示，不和本插件的計數相加。只讀、不改 HoardFarm 的檔案，HoardFarm 移除後也能匯入。\n" +
                        "再按一次是取代，不會重複累加。自動刷寶的設定不搬（本插件不做自動進出副本）。");
        var done = LegacyImport.MigratedSummary();
        if (done != null)
            TcUi.Status(TcTone.Unknown, done);
    }

    private static void Toggle(string label, Func<bool> get, Action<bool> set)
    {
        var v = get();
        if (ImGui.Checkbox(label, ref v))
        {
            set(v);
            Config.Save();
        }
    }

    private static void ColorPicker(string label, Func<uint> get, Action<uint> set)
    {
        var v = ImGui.ColorConvertU32ToFloat4(get());
        if (ImGui.ColorEdit4(label, ref v, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
            set(ImGui.ColorConvertFloat4ToU32(v));
        if (ImGui.IsItemDeactivatedAfterEdit())
            Config.Save();
    }

    private static void SliderInt(string label, Func<int> get, Action<int> set, int min, int max)
    {
        var v = get();
        ImGui.SetNextItemWidth(TcUi.Px(150));
        if (ImGui.SliderInt(label, ref v, min, max))
            set(Math.Clamp(v, min, max));
        if (ImGui.IsItemDeactivatedAfterEdit())
            Config.Save();
    }

    private void DrawLocationsTab()
    {
        var svc = LocationsSvc;
        Toggle("啟用陷阱與寶藏位置（記錄、標記、IPC）", () => conf.EnableLocations, v => conf.EnableLocations = v);
        if (LegacyGate.PalacePalLoaded)
            TcUi.Status(TcTone.Caution, "（PalacePal 在線，暫停）", true);
        TcUi.InfoMarker("記錄你看到或踩到的陷阱與受詛咒藏寶箱位置，在地面與深宮地圖上標出可能位置，並提供 IPC 給 BossModReborn 等插件。\n" +
                        "PalacePal 在線時本功能整個停用（含踩陷阱偵測與 IPC），避免重複。");

        ImGui.Separator();
        ImGui.TextUnformatted("社群資料（Palantir）");
        var mode = (PalantirMode)conf.PalantirMode;
        TcUi.Status(mode switch
        {
            PalantirMode.OnlineDownloadOnly => TcTone.Ok,
            PalantirMode.Offline => TcTone.Unknown,
            _ => TcTone.Caution,
        }, mode switch
        {
            PalantirMode.OnlineDownloadOnly => "線上（只下載）",
            PalantirMode.Offline => "離線（只用自己的記錄）",
            _ => "尚未選擇：不連線，只用自己的記錄",
        }, true);
        if (ImGui.RadioButton("線上（只下載）", mode == PalantirMode.OnlineDownloadOnly) && mode != PalantirMode.OnlineDownloadOnly)
        {
            conf.PalantirMode = (int)PalantirMode.OnlineDownloadOnly;
            Config.Save();
        }
        TcUi.InfoMarker($"進入深層迷宮各區域時，從 {PalantirDownloader.Url} 下載其他玩家回報的陷阱與寶藏位置（以匿名帳號連線）。\n" +
                        "本插件不會上傳任何資料：沒有回報位置、也沒有統計或錯誤回報。");
        ImGui.SameLine();
        if (ImGui.RadioButton("離線", mode == PalantirMode.Offline) && mode != PalantirMode.Offline)
        {
            conf.PalantirMode = (int)PalantirMode.Offline;
            Config.Save();
            svc.OnModeChanged();
        }

        var running = connectionTestRunning;
        if (running) ImGui.BeginDisabled();
        var clicked = ImGui.Button("測試連線");
        if (running) ImGui.EndDisabled();
        if (clicked && !running)
        {
            connectionTestRunning = true;
            connectionTestResult = null;
            var downloader = svc.Downloader;
            _ = Task.Run(async () =>
            {
                try { connectionTestResult = await downloader.TestConnectionAsync().ConfigureAwait(false); }
                catch (Exception e) { connectionTestResult = $"連線失敗：{e.Message}"; }
                finally { connectionTestRunning = false; }
            });
        }
        TcUi.InfoMarker("只向伺服器要一次基本資訊（GET /metadata），不登入、不下載。");
        var status = svc.Downloader.Status;
        var result = connectionTestRunning ? "測試中…" : connectionTestResult;
        if (result != null)
            TcUi.Status(result.StartsWith("連線成功", StringComparison.Ordinal) ? TcTone.Ok : TcTone.Unknown, result, true);
        else if (status.State == EServerState.Unreachable && TcUi.Status(TcTone.Warning, "上次連線失敗", true))
            TcUi.Tooltip($"{status.Reason}\n{status.RetryAfterUtc?.ToLocalTime():HH:mm} 前不自動重試；按「測試連線」會立刻重試。");

        ImGui.Separator();
        Toggle("在地面標出陷阱與寶藏位置", () => conf.ShowLocationMarkers, v => conf.ShowLocationMarkers = v);
        TcUi.InfoMarker("淡色＝可能位置（社群資料或以前看過、這次還沒確認）；實色＝你自己親眼確認過的位置。\n銀／金寶箱與出口由「疊加層」分頁的設定負責。");

        Toggle("陷阱", () => conf.LocTrapShow, v => conf.LocTrapShow = v);
        ImGui.SameLine();
        ColorPicker("##LocTrapColor", () => conf.LocTrapColor, v => conf.LocTrapColor = v);
        ImGui.SameLine();
        Toggle("填色##LocTrapFill", () => conf.LocTrapFill, v => conf.LocTrapFill = v);
        ImGui.SameLine();
        Toggle("用過魔陶器後依下列設定隱藏##LocTrapPom", () => conf.LocTrapOnlyVisibleAfterPomander, v => conf.LocTrapOnlyVisibleAfterPomander = v);

        Toggle("受詛咒藏寶箱", () => conf.LocHoardShow, v => conf.LocHoardShow = v);
        ImGui.SameLine();
        ColorPicker("##LocHoardColor", () => conf.LocHoardColor, v => conf.LocHoardColor = v);
        ImGui.SameLine();
        Toggle("填色##LocHoardFill", () => conf.LocHoardFill, v => conf.LocHoardFill = v);
        ImGui.SameLine();
        Toggle("用過魔陶器後依下列設定隱藏##LocHoardPom", () => conf.LocHoardOnlyVisibleAfterPomander, v => conf.LocHoardOnlyVisibleAfterPomander = v);

        ImGui.Indent();
        Toggle("用了咒印解除就隱藏陷阱", () => conf.HideTrapsOnSafety, v => conf.HideTrapsOnSafety = v);
        Toggle("用了全景就隱藏陷阱（改看實際現形的陷阱）", () => conf.HideTrapsOnSight, v => conf.HideTrapsOnSight = v);
        Toggle("用了感知寶藏或本層已挖到就隱藏寶藏", () => conf.HideHoardOnIntuition, v => conf.HideHoardOnIntuition = v);
        ImGui.Unindent();

        Toggle("踩到陷阱後，本層隱藏該處的陷阱標記", () => conf.HideSteppedTraps, v => conf.HideSteppedTraps = v);
        TcUi.InfoMarker($"陷阱一層只觸發一次；觸發點水平 {SteppedTrapState.Radius:F0} 米內的標記本層不再畫，換層恢復。");
        Toggle("踩到陷阱時記錄位置（動作效果）", () => conf.RecordTriggeredTraps, v => conf.RecordTriggeredTraps = v);
        TcUi.Status(TcTone.Unknown, svc.TrapHookStatus, true);
        TcUi.InfoMarker("讀遊戲已解析的動作效果，認出踩到陷阱就記下位置（不改任何遊戲資料）。只在深層迷宮裡、PalacePal 不在線時掛上。");

        var alpha = conf.UnconfirmedMarkerAlpha;
        ImGui.SetNextItemWidth(TcUi.Px(150));
        if (ImGui.SliderFloat("淡色標記的不透明度", ref alpha, 0.05f, 1f, "%.2f"))
            conf.UnconfirmedMarkerAlpha = Math.Clamp(alpha, 0.05f, 1f);
        if (ImGui.IsItemDeactivatedAfterEdit())
            Config.Save();

        SliderInt("陷阱回報門檻", () => conf.CommunityTrapThreshold, v => conf.CommunityTrapThreshold = v, 0, CommunityThreshold.Max);
        SliderInt("寶藏回報門檻", () => conf.CommunityHoardThreshold, v => conf.CommunityHoardThreshold = v, 0, CommunityThreshold.Max);
        TcUi.InfoMarker("社群下載的點至少要有這麼多次回報才顯示（0＝全部顯示）；你看過或確認過的點不受影響。IPC 給別的插件的清單也套用同一個門檻。");

        var territory = ClientState.TerritoryType;
        var snap = svc.Database.GetSnapshot(territory);
        TcUi.Status(TcTone.Unknown, $"本機位置庫 {svc.Database.LocalCount} 點、本次下載 {svc.Database.DownloadedCount} 點；目前區域：陷阱 {snap.Traps.Length}、寶藏 {snap.Hoards.Length}、我方確認 {svc.Confirmed.CountFor(territory)}");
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
