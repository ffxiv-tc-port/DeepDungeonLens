using System.Collections.Generic;
using DeepDungeonLens.Data;
using DeepDungeonLens.Model;

namespace DeepDungeonLens.Service;

/// <summary>
/// 疊加層用的怪物資料（NecroLens 欄位）。只收主檔有 NecroLens 感知資料的怪：沒收的怪走「其他物件」分類鏈，
/// 與 NecroLens 讀 allMobs.json 時相同。
/// </summary>
public class MobInfoService
{
    public readonly Dictionary<uint, MobInfo> MobInfoDictionary = new();

    public MobInfoService()
    {
        foreach (var (id, e) in DdData.Mobs)
        {
            if (!e.HasNecroLens) continue;
            MobInfoDictionary[id] = new MobInfo
            {
                Id = id,
                AggroType = (ESPObject.ESPAggroType)e.Aggro,
                DangerLevel = e.Danger >= 0 ? (ESPObject.ESPDangerLevel)e.Danger : null,
                Patrol = e.Has(MobFlags.Patrol),
                BossOrAdd = e.Has(MobFlags.BossOrAdd),
                Special = e.Has(MobFlags.Special),
            };
        }

        PluginLog.Information($"[DeepDungeonLens] 內建怪物資料 {DdData.Mobs.Count} 筆（疊加層用 {MobInfoDictionary.Count} 筆）。");
    }
}
