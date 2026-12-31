using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Hooking;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace DeepDungeonLens.Locations;

/// <summary>
/// DD-08 踩到陷阱偵測（動作效果）。改寫自 PalacePal（AGPL-3.0）DependencyInjection/GameHooks.cs，有修改：只留動作效果、加上啟用閘門。
/// 契約：位址取 CS 的 <c>ActionEffectHandler.Addresses.Receive</c>，解不到＝停用（不擲、不影響載入）；
/// detour 只讀遊戲已解析的 header／施放者座標、只把 Vector3 放進佇列，原函式在 try 之外一律呼叫；
/// <see cref="SetArmed"/>／<see cref="Dispose"/> 只在 framework 執行緒呼叫。
/// </summary>
internal sealed unsafe class TrapEffectHook : IDisposable
{
    // 踩到陷阱時的動作 ID（移植自 Palantir）：地雷、誘餌、弱化、妨礙、蛙變、獺獺（天之御柱）、貓頭小鷹（正統優雷卡）、朝聖者之路的陷阱。
    private static readonly HashSet<uint> TrapActionIds = new() { 6275, 6276, 6277, 6278, 6279, 11287, 32375, 44038 };

    private delegate void ReceiveDelegate(uint casterEntityId, Character* caster, Vector3* targetPos,
        ActionEffectHandler.Header* header, nint effects, nint targetEntityIds);

    private Hook<ReceiveDelegate>? hook;
    private volatile bool armed;
    private bool failed;

    public ConcurrentQueue<Vector3> TriggeredPositions { get; } = new();

    /// <summary>true＝位址或建立 hook 失敗，本次載入不再嘗試。</summary>
    public bool Unavailable => failed;

    public bool Enabled => hook?.IsEnabled == true;

    /// <summary>每幀呼叫；狀態變了才真的 Enable／Disable。第一次需要時才建立 hook。</summary>
    public void SetArmed(bool wanted)
    {
        armed = wanted;
        if (failed) return;
        if (wanted && hook == null && !TryCreate()) return;
        if (hook == null) return;

        if (wanted && !hook.IsEnabled) hook.Enable();
        else if (!wanted && hook.IsEnabled) hook.Disable();
    }

    private bool TryCreate()
    {
        nint address = ActionEffectHandler.Addresses.Receive.Value;
        if (address == 0)
        {
            failed = true;
            PluginLog.Information("[DeepDungeonLens] 找不到動作效果的處理函式（遊戲改版？），「踩到陷阱時記錄陷阱」停用；其他功能不受影響。");
            return false;
        }

        try
        {
            hook = Svc.Hook.HookFromAddress<ReceiveDelegate>(address, Detour);
            PluginLog.Information($"[DeepDungeonLens] 踩到陷阱偵測（動作效果）已建立，函式位址 0x{(long)address:X}。");
            return true;
        }
        catch (Exception e)
        {
            hook?.Dispose();
            hook = null;
            failed = true;
            PluginLog.Information($"[DeepDungeonLens] 無法掛上動作效果的處理函式（{e.Message}），「踩到陷阱時記錄陷阱」停用；其他功能不受影響。");
            return false;
        }
    }

    // 陷阱實體的座標在觸發時才移到真正位置，所以先取施放者、取不到再用目標座標。
    private void Detour(uint casterEntityId, Character* caster, Vector3* targetPos, ActionEffectHandler.Header* header,
        nint effects, nint targetEntityIds)
    {
        try
        {
            if (armed && header != null && TrapActionIds.Contains(header->ActionId))
            {
                Vector3 position = caster != null ? caster->GameObject.Position : Vector3.Zero;
                if (position.LengthSquared() < 0.01f && targetPos != null)
                    position = *targetPos;
                if (position.LengthSquared() >= 0.01f)
                    TriggeredPositions.Enqueue(position);
            }
        }
        catch (Exception e)
        {
            util.ErrorOnce.Log(e, "[DeepDungeonLens] 動作效果 hook 處理失敗");
        }

        hook!.OriginalDisposeSafe(casterEntityId, caster, targetPos, header, effects, targetEntityIds);
    }

    public void Dispose()
    {
        armed = false;
        hook?.Dispose();
        hook = null;
    }
}
