using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Plugin.Ipc;
using DeepDungeonLens.Locations;

namespace DeepDungeonLens.Service;

/// <summary>
/// DD-12 位置類 IPC 9 支，形狀與 PalacePal 的同名端點相同（BossModReborn 讀的那 9 支），名稱換前綴。🔴 名稱定了就不改、型別不改。
/// Locations.*＝位置庫（下載＋本機，扣掉回報次數未達門檻的下載點）；Visible.*＝上一幀物件表裡真的有的；OwnConfirmed.*＝我方確認庫。
/// 每次回新 List、例外回空清單；Visible.GetLocationsAgeMillis 回 -1＝不知道（不要畫成 0）。
/// PalacePal 在線時取消註冊（呼叫端拿到 IpcNotReadyError，退回讀舊名）；只在 framework 執行緒註冊／取消。讀端只碰不可變快照。
/// </summary>
public sealed class LocationIpc : IDisposable
{
    public const int ApiVersion = 1;

    public const string LocationsApiVersionName = "DeepDungeonLens.Locations.ApiVersion";
    public const string GetTrapLocationsName = "DeepDungeonLens.Locations.GetTrapLocations";
    public const string GetHoardLocationsName = "DeepDungeonLens.Locations.GetHoardLocations";
    public const string VisibleApiVersionName = "DeepDungeonLens.Visible.ApiVersion";
    public const string GetVisibleHoardLocationsName = "DeepDungeonLens.Visible.GetHoardLocations";
    public const string GetVisibleLocationsAgeMillisName = "DeepDungeonLens.Visible.GetLocationsAgeMillis";
    public const string OwnConfirmedApiVersionName = "DeepDungeonLens.OwnConfirmed.ApiVersion";
    public const string GetOwnConfirmedTrapLocationsName = "DeepDungeonLens.OwnConfirmed.GetTrapLocations";
    public const string GetOwnConfirmedHoardLocationsName = "DeepDungeonLens.OwnConfirmed.GetHoardLocations";

    private readonly LocationService service;
    private readonly ICallGateProvider<int> locationsApi;
    private readonly ICallGateProvider<ushort, List<Vector3>> traps;
    private readonly ICallGateProvider<ushort, List<Vector3>> hoards;
    private readonly ICallGateProvider<int> visibleApi;
    private readonly ICallGateProvider<ushort, List<Vector3>> visibleHoards;
    private readonly ICallGateProvider<ushort, int> visibleAge;
    private readonly ICallGateProvider<int> ownApi;
    private readonly ICallGateProvider<ushort, List<Vector3>> ownTraps;
    private readonly ICallGateProvider<ushort, List<Vector3>> ownHoards;

    private readonly object logLock = new();
    private readonly string?[] lastSummary = new string?[5];
    private bool registered;

    internal LocationIpc(LocationService service)
    {
        this.service = service;
        locationsApi = PluginInterface.GetIpcProvider<int>(LocationsApiVersionName);
        traps = PluginInterface.GetIpcProvider<ushort, List<Vector3>>(GetTrapLocationsName);
        hoards = PluginInterface.GetIpcProvider<ushort, List<Vector3>>(GetHoardLocationsName);
        visibleApi = PluginInterface.GetIpcProvider<int>(VisibleApiVersionName);
        visibleHoards = PluginInterface.GetIpcProvider<ushort, List<Vector3>>(GetVisibleHoardLocationsName);
        visibleAge = PluginInterface.GetIpcProvider<ushort, int>(GetVisibleLocationsAgeMillisName);
        ownApi = PluginInterface.GetIpcProvider<int>(OwnConfirmedApiVersionName);
        ownTraps = PluginInterface.GetIpcProvider<ushort, List<Vector3>>(GetOwnConfirmedTrapLocationsName);
        ownHoards = PluginInterface.GetIpcProvider<ushort, List<Vector3>>(GetOwnConfirmedHoardLocationsName);
        Sync(LegacyGate.PalacePalLoaded);
    }

    /// <summary>framework 執行緒：PalacePal 在線狀態變了就切換註冊。</summary>
    public void Sync(bool palacePalLoaded)
    {
        if (palacePalLoaded == !registered) return;
        try
        {
            if (palacePalLoaded) Unregister();
            else Register();
        }
        catch (Exception e)
        {
            PluginLog.Error(e, "[DeepDungeonLens] 切換位置 IPC 註冊狀態失敗");
        }
    }

    private void Register()
    {
        locationsApi.RegisterFunc(() => ApiVersion);
        traps.RegisterFunc(t => Locations(t, trap: true));
        hoards.RegisterFunc(t => Locations(t, trap: false));
        visibleApi.RegisterFunc(() => ApiVersion);
        visibleHoards.RegisterFunc(VisibleHoards);
        visibleAge.RegisterFunc(VisibleAge);
        ownApi.RegisterFunc(() => ApiVersion);
        ownTraps.RegisterFunc(t => OwnConfirmed(t, EConfirmedKind.Trap));
        ownHoards.RegisterFunc(t => OwnConfirmed(t, EConfirmedKind.Hoard));
        registered = true;
        PluginLog.Information("[DeepDungeonLens] 已註冊位置 IPC 9 支（DeepDungeonLens.Locations／Visible／OwnConfirmed.*）。");
    }

    private void Unregister()
    {
        foreach (var unregister in new Action[]
                 {
                     locationsApi.UnregisterFunc, traps.UnregisterFunc, hoards.UnregisterFunc, visibleApi.UnregisterFunc,
                     visibleHoards.UnregisterFunc, visibleAge.UnregisterFunc, ownApi.UnregisterFunc, ownTraps.UnregisterFunc,
                     ownHoards.UnregisterFunc,
                 })
        {
            try { unregister(); }
            catch (Exception e) { PluginLog.Error(e, "[DeepDungeonLens] 取消註冊位置 IPC 失敗"); }
        }

        if (registered)
            PluginLog.Information("[DeepDungeonLens] PalacePal 在線或插件卸載：已取消註冊位置 IPC 9 支。");
        registered = false;
    }

    public void Dispose() => Unregister();

    private List<Vector3> Locations(ushort territory, bool trap)
    {
        try
        {
            var snap = service.Database.GetSnapshot(territory);
            var list = new List<Vector3>(trap ? snap.Traps : snap.Hoards);
            LogIfChanged(trap ? 0 : 1, territory, trap ? "位置庫陷阱" : "位置庫寶藏", list.Count);
            return list;
        }
        catch (Exception e)
        {
            PluginLog.Warning(e, $"[DeepDungeonLens] IPC 查詢區域 {territory} 的位置庫失敗，回傳空清單");
            return new List<Vector3>();
        }
    }

    private List<Vector3> OwnConfirmed(ushort territory, EConfirmedKind kind)
    {
        try
        {
            var list = new List<Vector3>(service.Confirmed.GetSnapshot().Get(territory, kind));
            LogIfChanged(kind == EConfirmedKind.Trap ? 2 : 3, territory, kind == EConfirmedKind.Trap ? "我方確認陷阱" : "我方確認寶藏", list.Count);
            return list;
        }
        catch (Exception e)
        {
            PluginLog.Warning(e, $"[DeepDungeonLens] IPC 查詢區域 {territory} 的我方確認庫失敗，回傳空清單");
            return new List<Vector3>();
        }
    }

    private List<Vector3> VisibleHoards(ushort territory)
    {
        try
        {
            var snap = service.Visible;
            if (snap == null || snap.Territory != territory) return new List<Vector3>();
            var list = new List<Vector3>(snap.Hoards);
            LogIfChanged(4, territory, "現在看得到的寶藏", list.Count);
            return list;
        }
        catch (Exception e)
        {
            PluginLog.Warning(e, $"[DeepDungeonLens] IPC 查詢區域 {territory} 現在看得到的寶藏失敗，回傳空清單");
            return new List<Vector3>();
        }
    }

    private int VisibleAge(ushort territory)
    {
        try
        {
            var snap = service.Visible;
            if (snap == null || snap.Territory != territory) return -1;
            return (int)Math.Clamp(Environment.TickCount64 - snap.CapturedAtTicks, 0L, int.MaxValue);
        }
        catch
        {
            return -1;
        }
    }

    private void LogIfChanged(int slot, ushort territory, string what, int count)
    {
        string summary = $"{territory}/{count}";
        lock (logLock)
        {
            if (lastSummary[slot] == summary) return;
            lastSummary[slot] = summary;
        }

        PluginLog.Information($"[DeepDungeonLens] IPC 查詢區域 {territory} 的{what}：回傳 {count} 個座標");
    }
}
