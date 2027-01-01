using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using DeepDungeonLens.Radar;
using DeepDungeonLens.util;

namespace DeepDungeonLens.Windows;

/// <summary>DD-13 深宮地圖視窗：畫 <see cref="Minimap"/>，下面用灰字說明這一層畫不出來或不完整的部分。</summary>
public sealed class RadarWindow : Window
{
    private static readonly Vector4 ColorUnknownText = new(0.7f, 0.7f, 0.7f, 1f);

    private readonly RadarService radar;
    private readonly Minimap minimap;

    public RadarWindow(RadarService radar) : base("深宮地圖###DeepDungeonLensRadar",
                                                  ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing |
                                                  ImGuiWindowFlags.NoNavFocus)
    {
        this.radar = radar;
        minimap = new Minimap(radar, Config);
        RespectCloseHotkey = false;
        IsOpen = true;
    }

    public override bool DrawConditions() => Config.EnableRadar && radar.Active;

    public override void Draw()
    {
        minimap.Draw();

        // 說明文字折在地圖寬度內，免得自動縮放的視窗被一行長字撐寬。
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + minimap.View.Size.X);
        try
        {
            if (minimap.RadarUnavailable)
                ImGui.TextColored(ColorUnknownText, "雷達模式需要你的確切位置，但這一層目前對不上房間座標，算不出來——先改為顯示整張地圖。");
            else if (minimap.TerrainFallback != RadarTerrainStatus.Off)
                ImGui.TextColored(ColorUnknownText, minimap.TerrainFallback switch
                {
                    RadarTerrainStatus.WrongResolution => "這一層的地形資料解析度不是雷達需要的 0.5 碼，雷達改用房間格子畫法。",
                    RadarTerrainStatus.Failed => "這一層的地形圖建立失敗，雷達改用房間格子畫法（細節寫在 log）。",
                    _ => "這一層沒有地形資料，雷達改用房間格子畫法。",
                });
            else if (minimap.View.IsWorld && radar.Terrain.Connectivity == RadarConnectivity.NoRoomFlags)
                ImGui.TextColored(ColorUnknownText, "這一層的房間配置還沒讀到，雷達先畫出所有可能的通道，包括這一層其實沒開的。");
            else if (minimap.View.IsWorld && radar.Terrain.Connectivity == RadarConnectivity.Mismatch)
                ImGui.TextColored(ColorUnknownText, "這一層的房間連通對不上地形資料，雷達改畫所有可能的通道，包括這一層其實沒開的（細節寫在 log）。");
            if (radar.HoardDetected > 0 && radar.HoardSpots == null && Config.MinimapShowHoard)
                ImGui.TextColored(ColorUnknownText, "埋藏的寶藏：這一層偵測到了，但放不上小地圖（內建的房間座標與這張地圖對不上）。");
            if (radar.Coords.State == RoomCoordState.Mismatch)
                ImGui.TextColored(ColorUnknownText, string.Format("這一層無法顯示寶箱位置：內建的房間座標與這張地圖對不上（你距離遊戲所回報的所在房間中心 {0:f0} 公尺）。", radar.Coords.Distance));

            // 偵測範圍外的房間根本不在物件表裡：「沒有數字」不等於「已清空」，所以這行常駐。
            if (Config.MinimapShowRoomEnemies)
                ImGui.TextColored(ColorUnknownText, radar.RoomEnemies != null
                    ? "敵人數只涵蓋你周圍已載入的範圍——沒有數字不代表該房間已清空。"
                    : "這一層無法顯示各房間的敵人數（房間座標對不上）。");
            else if (Config.MinimapShowMobs && radar.Coords.State == RoomCoordState.Ok)
                ImGui.TextColored(ColorUnknownText, "敵人標記只涵蓋你周圍已載入的範圍——地圖上沒有點的房間不一定已清空。");
        }
        finally
        {
            ImGui.PopTextWrapPos();
        }
    }
}
