using System;
using Dalamud.Plugin.Ipc;
using DeepDungeonLens.Data;

namespace DeepDungeonLens.Service;

/// <summary>
/// 對外 IPC（DD-12 的前兩支）。🔴 名稱定了就不改、型別不改；要改形狀就換新名。
/// <c>DeepDungeonLens.GetMobVulnerabilities</c>：<c>Func&lt;uint,int&gt;</c>，參數＝BNpcName id（<c>IBattleNpc.NameId</c>）；
/// -1＝不知道（沒有 MonsterDex 資料，或非頭目沒寫弱點），頭目沒寫＝0；否則 bit0 眩暈、bit1 加重、bit2 睡眠、bit3 束縛、bit4 減速。
/// <c>DeepDungeonLens.GetMobThreat</c>：<c>Func&lt;uint,int&gt;</c>，參數同上；1 容易、2 注意、3 危險、4 極度危險，-1＝不知道。
/// 兩支都與 <c>MonsterDex.*</c> 同型別同語意；刻意換名：Dalamud 一個 IPC 名字只有一個 Func 槽位，同名會和舊插件互相清掉。資料是不可變表，任何執行緒呼叫都安全。
/// </summary>
public sealed class IpcProvider : IDisposable
{
    public const string GetMobVulnerabilitiesName = "DeepDungeonLens.GetMobVulnerabilities";
    public const string GetMobThreatName = "DeepDungeonLens.GetMobThreat";

    private ICallGateProvider<uint, int>? vulnerabilities;
    private ICallGateProvider<uint, int>? threat;

    public IpcProvider()
    {
        vulnerabilities = PluginInterface.GetIpcProvider<uint, int>(GetMobVulnerabilitiesName);
        vulnerabilities.RegisterFunc(DdData.GetVulnerabilities);
        threat = PluginInterface.GetIpcProvider<uint, int>(GetMobThreatName);
        threat.RegisterFunc(DdData.GetThreat);
        PluginLog.Information($"[DeepDungeonLens] 已註冊 IPC：{GetMobVulnerabilitiesName}、{GetMobThreatName}");
    }

    public void Dispose()
    {
        try { vulnerabilities?.UnregisterFunc(); }
        catch (Exception e) { PluginLog.Error(e, $"取消註冊 IPC {GetMobVulnerabilitiesName} 失敗"); }
        try { threat?.UnregisterFunc(); }
        catch (Exception e) { PluginLog.Error(e, $"取消註冊 IPC {GetMobThreatName} 失敗"); }
        vulnerabilities = null;
        threat = null;
    }
}
