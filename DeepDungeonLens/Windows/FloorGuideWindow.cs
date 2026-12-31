using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using DeepDungeonLens.Data;
using DeepDungeonLens.Service;
using DeepDungeonLens.util;

namespace DeepDungeonLens.Windows;

/// <summary>DD-05：每一層（頭目層除外）顯示這一段樓層的指南（MonsterDex 的樓層視窗）。指南字串在框架執行緒換層時查一次。</summary>
public sealed class FloorGuideWindow : Window, IDisposable
{
    private byte dungeon;
    private int floor = -1;
    private string? guide;
    private string[] lines = [];
    private float wrapWidth;
    private float wrapFontSize;

    public FloorGuideWindow() : base("樓層指南###DeepDungeonLensFloorGuide",
                                     ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing |
                                     ImGuiWindowFlags.NoNavFocus)
    {
        RespectCloseHotkey = false;
        IsOpen = true;
    }

    public void Start() => Framework.Update += OnUpdate;

    public void Dispose() => Framework.Update -= OnUpdate;

    private void OnUpdate(IFramework framework)
    {
        try
        {
            if (Config.HideFloorGuide || LegacyGate.DeepDungeonDexLoaded || !DeepDungeonUtil.InDeepDungeon ||
                !DungeonService.Ready)
            {
                guide = null;
                floor = -1;
                return;
            }

            byte d = DeepDungeonUtil.InPotD ? (byte)1 : DeepDungeonUtil.InHoH ? (byte)2 :
                     DeepDungeonUtil.InEO ? (byte)3 : DeepDungeonUtil.InPT ? (byte)4 : (byte)0;
            var f = DungeonService.FloorDetails.CurrentFloor;
            if (d == dungeon && f == floor) return;
            dungeon = d;
            floor = f;
            guide = f <= 0 || f % 10 == 0 ? null : DdData.FloorGuide(d, f);
            wrapWidth = -1;
        }
        catch (Exception e)
        {
            guide = null;
            ErrorOnce.Log(e, "讀取樓層指南時發生例外");
        }
    }

    public override bool DrawConditions() => guide != null;

    public override void PreDraw()
    {
        Flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNavFocus;
        if (Config.MobInfoClickThrough) Flags |= ImGuiWindowFlags.NoInputs;
        BgAlpha = Math.Clamp(Config.MobInfoOpacity, 0f, 1f);
    }

    public override void Draw()
    {
        var text = guide;
        if (text == null) return;
        var fontSize = ImGui.GetFontSize();
        var width = fontSize * 24f;
        if (width != wrapWidth || fontSize != wrapFontSize)
        {
            lines = MobInfoWindow.Wrap(text, width, static s => ImGui.CalcTextSize(s).X);
            wrapWidth = width;
            wrapFontSize = fontSize;
        }
        foreach (var line in lines) ImGui.TextUnformatted(line);
    }
}
