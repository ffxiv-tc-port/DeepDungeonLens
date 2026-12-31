using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using DeepDungeonLens.Data;
using DeepDungeonLens.Service;
using DeepDungeonLens.util;

namespace DeepDungeonLens.Windows;

/// <summary>
/// DD-05：選取深層迷宮的敵人時顯示感知、威脅、弱點與備註（MonsterDex 的主視窗）。
/// 目標只在框架執行緒抄下 NameId／名字，繪製端只讀這份快照；不跨幀持有任何 ObjectTable 包裝。
/// </summary>
public sealed class MobInfoWindow : Window, IDisposable
{
    public const int MinFontSize = 10;
    public const int MaxFontSize = 40;

    private static readonly uint[] WeaknessIcons = [215004, 215002, 215009, 215013, 215003];
    private static readonly Weakness[] WeaknessBits = [Weakness.Stun, Weakness.Heavy, Weakness.Slow, Weakness.Sleep, Weakness.Bind];
    private static readonly string[] WeaknessNames = ["眩暈", "加重", "減速", "睡眠", "束縛"];
    private const uint UndeadIcon = 215461;
    private const Weakness AllUnknown = Weakness.StunUnknown | Weakness.HeavyUnknown | Weakness.SlowUnknown |
                                        Weakness.SleepUnknown | Weakness.BindUnknown;

    private static readonly Vector4 KnownColor = new(1, 1, 1, 1);
    private static readonly Vector4 UnknownColor = new(0.75f, 0.75f, 0.75f, 0.75f);
    private static readonly Vector4 InactiveColor = new(0.5f, 0.5f, 0.5f, 0.5f);

    private uint nameId;
    private string name = string.Empty;
    private string nameWithId = string.Empty;
    private bool hasTarget;

    private IFontHandle? font;
    private int builtFontSize;

    private uint wrapId;
    private float wrapWidth;
    private float wrapFontSize;
    private string[] wrapped = [];

    public MobInfoWindow() : base("怪物資訊###DeepDungeonLensMobInfo",
                                  ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing |
                                  ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoTitleBar)
    {
        RespectCloseHotkey = false;
        IsOpen = true;
    }

    public void Start() => Framework.Update += OnUpdate;

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
        font?.Dispose();
        font = null;
    }

    private void OnUpdate(IFramework framework)
    {
        try
        {
            if (!Config.ShowMobInfo || LegacyGate.DeepDungeonDexLoaded || !DeepDungeonUtil.InDeepDungeon ||
                Condition[ConditionFlag.PvPDisplayActive] ||
                TargetManager.Target is not IBattleNpc { BattleNpcKind: BattleNpcSubKind.Enemy } npc)
            {
                hasTarget = false;
                return;
            }

            var id = npc.NameId;
            if (!hasTarget || id != nameId)
            {
                nameId = id;
                name = npc.Name.TextValue;
                nameWithId = $"{name} ({id})";
            }
            hasTarget = true;
        }
        catch (Exception e)
        {
            hasTarget = false;
            ErrorOnce.Log(e, "讀取怪物資訊目標時發生例外");
        }
    }

    public override bool DrawConditions() => hasTarget;

    public override void PreDraw()
    {
        var size = Math.Clamp(Config.MobInfoFontSize, MinFontSize, MaxFontSize);
        if (font == null || (size != builtFontSize && !ImGui.IsAnyItemActive()))
        {
            font?.Dispose();
            // 負值＝Dalamud 預設字級的倍數，跟著使用者的全域字級走。
            font = PluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(
                e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(-(size / 16f))));
            builtFontSize = size;
        }

        Flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing |
                ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoTitleBar;
        if (Config.MobInfoClickThrough) Flags |= ImGuiWindowFlags.NoInputs;
        BgAlpha = Math.Clamp(Config.MobInfoOpacity, 0f, 1f);
    }

    public override void Draw()
    {
        using var pushed = font?.Push();
        ImGui.TextUnformatted(Config.MobInfoShowId ? nameWithId : name);

        var known = DdData.TryGet(nameId, out var entry);
        DrawAggro(known, entry);
        ImGui.SameLine();
        DrawThreat(known ? entry.Threat : (sbyte)-1);

        ImGui.TextUnformatted("弱點");
        ImGui.SameLine();
        DrawWeakness(known, entry);

        if (DdData.Notes.TryGetValue(nameId, out var note))
        {
            ImGui.Spacing();
            ImGui.TextUnformatted("備註：");
            foreach (var line in Wrapped(note)) ImGui.TextUnformatted(line);
        }
    }

    // 感知以 NecroLens 資料為準（已套實機確認），沒有才用 MonsterDex；兩邊都沒有畫灰色「?」。
    private static void DrawAggro(bool known, MobEntry e)
    {
        string? text = null;
        if (known && e.HasNecroLens)
            text = e.Aggro switch { 0 => "視覺感知", 1 => "聽覺感知", 2 => "接近感知", _ => null };
        if (text == null && known)
            text = e.MdAggro switch
            {
                1 => "視覺感知", 2 => "聽覺感知", 3 => "接近感知", 4 => "首領", 5 => "低生命值感知", 6 => "魔法感知", _ => null
            };
        if (text == null) ImGui.TextDisabled("感知 ?");
        else ImGui.TextUnformatted(text);
    }

    private static void DrawThreat(sbyte threat)
    {
        switch (threat)
        {
            case 1: ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(0xFF00FF00), "容易"); break;
            case 2: ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(0xFF00FFFF), "注意"); break;
            case 3: ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(0xFF0000FF), "危險"); break;
            case 4: ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(0xFFFF00FF), "極度危險"); break;
            default: ImGui.TextDisabled("威脅程度 ?"); break;
        }
    }

    // 沒有 MonsterDex 資料或非頭目沒寫弱點＝每格都畫成未知（灰底加「?」），不可畫成全部不吃。
    private void DrawWeakness(bool known, MobEntry e)
    {
        var unknown = !known || e.Vulnerabilities < 0;
        var showUndead = nameId is not (>= 7262 and <= 7610) &&
                         ClientState.TerritoryType is >= 561 and <= 565 or >= 593 and <= 607;
        var weakness = unknown ? AllUnknown | (showUndead ? Weakness.UndeadUnknown : 0) : (Weakness)e.Weakness;

        var fontSize = ImGui.GetFontSize();
        var size = new Vector2(fontSize * 1.5f, fontSize * 2f);
        for (var i = 0; i < WeaknessIcons.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            DrawIcon(WeaknessIcons[i], size, weakness, WeaknessBits[i], WeaknessNames[i]);
        }

        if (showUndead || (weakness & Weakness.Undead) != 0)
        {
            ImGui.SameLine();
            DrawIcon(UndeadIcon, size, weakness, Weakness.Undead, "不死");
        }
    }

    private static void DrawIcon(uint iconId, Vector2 size, Weakness weakness, Weakness bit, string label)
    {
        var unknownBit = (Weakness)((ushort)bit << 6);
        var isUnknown = (weakness & unknownBit) != 0;
        var color = isUnknown ? UnknownColor : (weakness & bit) != 0 ? KnownColor : InactiveColor;
        var min = ImGui.GetCursorScreenPos();
        ImGui.Image(TextureProvider.GetFromGameIcon(iconId).GetWrapOrEmpty().Handle, size, Vector2.Zero, Vector2.One, color);
        if (isUnknown)
        {
            var textSize = ImGui.CalcTextSize("?");
            ImGui.GetWindowDrawList().AddText(min + (size - textSize) / 2, 0xFFFFFFFF, "?");
        }

        if (ImGui.IsItemHovered())
            TcUiKit.TcUi.Tooltip(isUnknown ? $"{label}：不知道" : (weakness & bit) != 0 ? $"{label}：有效" : $"{label}：無效");
    }

    // 備註逐行斷行：先依半形空白分詞，單詞放不下（沒有空白的中文）再逐字斷；寬度、字級、目標沒變就沿用上次結果。
    private string[] Wrapped(string note)
    {
        var width = ImGui.GetFontSize() * 18f;
        var fontSize = ImGui.GetFontSize();
        if (wrapId == nameId && wrapWidth == width && wrapFontSize == fontSize) return wrapped;
        wrapId = nameId;
        wrapWidth = width;
        wrapFontSize = fontSize;
        wrapped = Wrap(note, width, static s => ImGui.CalcTextSize(s).X);
        return wrapped;
    }

    internal static string[] Wrap(string note, float width, Func<string, float> measure)
    {
        var lines = new List<string>();
        foreach (var paragraph in note.Split('\n'))
        {
            var s = "";
            foreach (var word in paragraph.Split(' '))
            {
                if (measure(s + word + " ") < width)
                {
                    s += word + " ";
                    continue;
                }
                if (s.Length > 0) lines.Add(s[..^1]);
                if (measure(word + " ") < width)
                {
                    s = word + " ";
                    continue;
                }
                var chunk = "";
                for (var i = 0; i < word.Length; i++)
                {
                    var len = char.IsHighSurrogate(word[i]) && i + 1 < word.Length && char.IsLowSurrogate(word[i + 1]) ? 2 : 1;
                    var c = word.Substring(i, len);
                    i += len - 1;
                    if (chunk.Length > 0 && measure(chunk + c) >= width)
                    {
                        lines.Add(chunk);
                        chunk = "";
                    }
                    chunk += c;
                }
                s = chunk + " ";
            }
            lines.Add(s.Length > 0 ? s[..^1] : s);
        }
        return lines.ToArray();
    }
}
