using System;
using Dalamud.Plugin.Services;
using DeepDungeonLens.util;

namespace DeepDungeonLens.Service;

/// <summary>
/// 舊插件（NecroLens／MonsterDex）在線就停用本插件的對應模組，避免疊加層重複、同時開箱。PalacePal 對應的模組（DD-06～09）還沒搬進來，所以不判它。
/// 每 5 秒與每次換區即時讀 <c>IExposedPlugin.IsLoaded</c>；不快取 <c>TryGetDalamudPlugin</c>、不用 EzThrottler。
/// 旗標只在框架執行緒寫；讀端在框架／繪製執行緒（同一條主執行緒）。
/// </summary>
public sealed class LegacyGate : IDisposable
{
    private const long PollIntervalMs = 5000;

    public static bool NecroLensLoaded { get; private set; }
    public static bool DeepDungeonDexLoaded { get; private set; }

    private long lastPollMs = long.MinValue / 2;
    private bool pollNow = true;

    public void Start()
    {
        Framework.Update += OnUpdate;
        ClientState.TerritoryChanged += OnTerritoryChanged;
    }

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
        ClientState.TerritoryChanged -= OnTerritoryChanged;
        NecroLensLoaded = DeepDungeonDexLoaded = false;
    }

    private void OnTerritoryChanged(ushort _) => pollNow = true;

    private void OnUpdate(IFramework framework)
    {
        var now = Environment.TickCount64;
        if (!pollNow && now - lastPollMs < PollIntervalMs) return;
        pollNow = false;
        lastPollMs = now;
        try
        {
            bool nl = false, md = false;
            foreach (var p in PluginInterface.InstalledPlugins)
            {
                if (!p.IsLoaded) continue;
                switch (p.InternalName)
                {
                    case "NecroLens": nl = true; break;
                    case "DeepDungeonDex": md = true; break;
                }
            }

            NecroLensLoaded = Flip(NecroLensLoaded, nl, "NecroLens", "疊加層、自動開箱與自動開主視窗");
            DeepDungeonDexLoaded = Flip(DeepDungeonDexLoaded, md, "MonsterDex", "怪物資訊視窗與樓層指南");
        }
        catch (Exception e)
        {
            ErrorOnce.Log(e, "讀取舊插件載入狀態時發生例外");
        }
    }

    private static bool Flip(bool was, bool now, string name, string modules)
    {
        if (was == now) return now;
        PluginLog.Information($"[DeepDungeonLens] {name} {(now ? "已載入，停用" : "已卸載，恢復")}：{modules}");
        DeepDungeonUtil.PrintChatMessage(now
            ? $"偵測到 {name} 已載入：本插件的{modules}先停用，避免重複顯示。"
            : $"{name} 已卸載：本插件的{modules}恢復運作。");
        return now;
    }

    /// <summary>設定頁列上用：舊插件在線時的一行狀態；都不在線回 null。</summary>
    public static string? StatusLine()
    {
        if (!NecroLensLoaded && !DeepDungeonDexLoaded) return null;
        var parts = new System.Collections.Generic.List<string>(2);
        if (NecroLensLoaded) parts.Add("NecroLens（停用疊加層、自動開箱、自動開主視窗）");
        if (DeepDungeonDexLoaded) parts.Add("MonsterDex（停用怪物資訊視窗、樓層指南）");
        return "舊插件在線：" + string.Join("、", parts);
    }
}
