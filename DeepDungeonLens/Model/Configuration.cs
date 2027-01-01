using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Dalamud.Configuration;
using DeepDungeonLens.Radar;

namespace DeepDungeonLens.Model;

[SuppressMessage("ReSharper", "InconsistentNaming")]
[Serializable]
public class Configuration : IPluginConfiguration
{
    public bool AutoOpenOnEnter { get; set; } = true;

    public bool EnableESP { get; set; } = true;

    public bool ShowPlayerDot { get; set; } = true;
    public bool ShowMobViews { get; set; } = true;
    public bool ShowCofferInteractionRange { get; set; } = true;
    public bool ShowPatrolArrow { get; set; } = true;

    public bool ShowMobVulnerabilities { get; set; } = true;

    // 名稱標籤字級＝Dalamud 預設字型大小的倍數。既有使用者的設定檔沒有這個鍵，吃到的就是這個初始值。
    public float NameLabelScale { get; set; } = 1.3f;

    // 只影響顯示；自動開箱的安全判斷不讀它。
    public bool ShowPossibleMimicChests { get; set; } = true;

    public bool HighlightCoffers { get; set; } = true;
    public bool HighlightPassage { get; set; } = true;

    public bool ShowBronzeCoffers { get; set; } = true;
    public bool ShowSilverCoffers { get; set; } = true;
    public bool ShowGoldCoffers { get; set; } = true;
    public bool ShowHoards { get; set; } = true;

    public bool ShowPassage { get; set; } = true;
    public bool ShowReturn { get; set; } = true;
    public bool ShowTraps { get; set; } = true;
    public bool ShowMimicCoffer { get; set; } = true;
    public bool ShowVotife { get; set; } = true;

    // 主視窗的「剩餘／預估還需」一列；純顯示。
    public bool ShowTimeBudget { get; set; } = true;

    // 主視窗的寶藏提示（魔石選格、準備檢查）；純顯示，插件不會替使用者用道具。
    public bool ShowHoardHints { get; set; } = true;

    public bool OpenChests { get; set; } = false;
    public bool OpenBronzeCoffers { get; set; } = true;
    public bool OpenSilverCoffers { get; set; } = true;
    public bool OpenGoldCoffers { get; set; } = true;
    public bool OpenHoards { get; set; } = true;

    public bool OpenUnsafeChests { get; set; } = false;

    public int Version { get; set; } = 1;
    
    public uint PlayerDotColor { get; set; } = 0xCC0000FF;
    public uint NormalAggroColor { get; set; } = 0xFF2A2AA5;
    public uint SoundAggroColor { get; set; } = 0xFFFF00FF;
    public uint PassageColor { get; set; } = 0xFFD0E040;
    public uint VotifeColor { get; set; } = 0xFFD0E040;
    
    public uint BronzeCofferColor { get; set; } = 0xFF13458B;
    public uint SilverCofferColor { get; set; } = 0xFFC0C0C0;
    public uint GoldCofferColor { get; set; } = 0xFF00D7FF;
    public uint HoardColor { get; set; } = 0xFF00D7FF;
    
    public bool ShowDebugInformation { get; set; } = false;

    // 設定頁的說明平常收在說明圖示裡；勾了就全部攤開（只影響設定視窗的呈現）。
    public bool ShowAllDescriptions { get; set; } = false;
    
    // DD-05 怪物資訊視窗＋樓層指南（預設值照 MonsterDex）。
    public bool ShowMobInfo { get; set; } = true;
    public bool HideFloorGuide { get; set; } = false;
    public bool MobInfoClickThrough { get; set; } = false;
    public bool MobInfoShowId { get; set; } = false;
    public int MobInfoFontSize { get; set; } = 16;
    public float MobInfoOpacity { get; set; } = 1f;

    // DD-13 深宮地圖：預設關，因為 BossmodReborn 的深宮自動化預設也畫同一張小地圖；雷達預設整層全部畫出。
    public bool EnableRadar { get; set; } = false;
    public bool MinimapRadar { get; set; } = true;
    public RadarViewMode MinimapRadarView { get; set; } = RadarViewMode.WholeFloor;
    public float MinimapRadarRooms { get; set; } = 5f;
    public bool MinimapRadarDetection { get; set; } = true;
    public bool MinimapRadarSeenOnly { get; set; } = false;
    public bool MinimapPlayerPosition { get; set; } = true;
    public float MinimapPlayerMarkerScale { get; set; } = 0.7f;
    public bool MinimapShowMobs { get; set; } = true;
    public bool MinimapShowRoomEnemies { get; set; } = true;
    public bool MinimapShowHoard { get; set; } = true;
    public bool MinimapExploredTrail { get; set; } = false;
    public bool MinimapShowLocations { get; set; } = true;

    // DD-06～08 陷阱與寶藏位置（預設值照 PalacePal）。
    public bool EnableLocations { get; set; } = true;
    public bool ShowLocationMarkers { get; set; } = true;
    public bool RecordTriggeredTraps { get; set; } = true;

    /// <summary>0＝還沒選（不連線）、1＝線上（只下載）、2＝離線。見 Locations.PalantirMode。</summary>
    public int PalantirMode { get; set; } = 0;

    /// <summary>Palantir 匿名帳號：「d:」＋DPAPI 密文（base64），或 DPAPI 不可用時「u:」＋明文。</summary>
    public string? PalantirAccount { get; set; }
    public string? PalantirAccountEntropy { get; set; }

    public bool LocTrapShow { get; set; } = true;
    public uint LocTrapColor { get; set; } = 0xFF0000FF;
    public bool LocTrapFill { get; set; } = false;
    public bool LocTrapOnlyVisibleAfterPomander { get; set; } = true;
    public bool LocHoardShow { get; set; } = true;
    public uint LocHoardColor { get; set; } = 0x66FFFF00;
    public bool LocHoardFill { get; set; } = false;
    public bool LocHoardOnlyVisibleAfterPomander { get; set; } = true;
    public bool HideTrapsOnSafety { get; set; } = true;
    public bool HideTrapsOnSight { get; set; } = true;
    public bool HideHoardOnIntuition { get; set; } = true;
    public bool HideSteppedTraps { get; set; } = true;
    public float UnconfirmedMarkerAlpha { get; set; } = 0.3f;
    public int CommunityTrapThreshold { get; set; } = 4;
    public int CommunityHoardThreshold { get; set; } = 2;

    /// <summary>
    /// 舊插件設定匯入的標記：鍵＝來源（NecroLens／DeepDungeonDex），值＝匯入時間（UTC）。
    /// 只寫在本插件自己的設定檔；不拿「自己的設定檔存不存在」當觸發條件（使用者按匯入前可能已存過預設值）。
    /// </summary>
    public Dictionary<string, DateTime> MigratedFrom { get; set; } = new();

    public void Save()
    {
        PluginInterface.SavePluginConfig(this);
    }
}
