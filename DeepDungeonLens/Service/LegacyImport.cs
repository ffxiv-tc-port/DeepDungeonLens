using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using DeepDungeonLens.Model;
using DeepDungeonLens.util;

namespace DeepDungeonLens.Service;

/// <summary>
/// 從 NecroLens／MonsterDex 的設定檔匯入設定。只在使用者按鈕時執行、只讀不寫舊檔（FileShare.ReadWrite，舊插件開著也能讀）。
/// NecroLens：同名同型別的屬性逐欄抄；MonsterDex：config.dat（v1～v4 二進位）裡與怪物資訊視窗相關的五項。
/// </summary>
public static class LegacyImport
{
    private const string NecroLensKey = "NecroLens";
    private const string MonsterDexKey = "DeepDungeonDex";

    // NecroLens 有、但本插件刻意不搬的欄位：Version 是本插件自己的格式版本，其餘三項是已拿掉的功能。
    private static readonly HashSet<string> SkipKeys = new(StringComparer.Ordinal)
        { "$type", "Version", "UniqueId", "OptInDataCollection", "Language" };

    private static string ConfigDir => PluginInterface.ConfigFile.Directory!.FullName;

    public static void ImportNecroLens()
    {
        var path = Path.Combine(ConfigDir, "NecroLens.json");
        try
        {
            if (!File.Exists(path))
            {
                Report($"找不到 NecroLens 的設定檔，沒有匯入任何設定。");
                return;
            }

            using var doc = JsonDocument.Parse(ReadShared(path));
            var props = typeof(Configuration).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                             .Where(p => p.CanWrite).ToDictionary(p => p.Name, StringComparer.Ordinal);
            int copied = 0;
            var skipped = new List<string>();
            foreach (var el in doc.RootElement.EnumerateObject())
            {
                if (SkipKeys.Contains(el.Name)) continue;
                if (!props.TryGetValue(el.Name, out var prop) || !TryConvert(el.Value, prop.PropertyType, out var value))
                {
                    skipped.Add(el.Name);
                    continue;
                }
                prop.SetValue(Config, value);
                copied++;
            }

            Finish(NecroLensKey, $"已從 NecroLens 匯入 {copied} 項設定" +
                                 (skipped.Count > 0 ? $"；略過 {skipped.Count} 項（{string.Join("、", skipped)}）。" : "。"));
            EspService.RebuildLabelFont();
        }
        catch (Exception e)
        {
            PluginLog.Warning(e, "[DeepDungeonLens] 匯入 NecroLens 設定失敗");
            Report($"匯入 NecroLens 設定失敗：{e.Message}");
        }
    }

    public static void ImportMonsterDex()
    {
        var dir = Path.Combine(ConfigDir, MonsterDexKey);
        // 與 MonsterDex 同序：先找上古的 config.json（內容同為二進位），再找 config.dat。
        var path = new[] { "config.json", "config.dat" }.Select(n => Path.Combine(dir, n)).FirstOrDefault(File.Exists);
        try
        {
            if (path == null)
            {
                Report("找不到 MonsterDex 的設定檔，沒有匯入任何設定。");
                return;
            }

            using var reader = new BinaryReader(new MemoryStream(ReadShared(path)));
            var version = reader.ReadByte();
            if (version is < 1 or > 4)
            {
                Report($"MonsterDex 設定檔版本 {version} 不認得，沒有匯入任何設定。");
                return;
            }

            var flags = reader.ReadByte();
            bool clickThrough, hideFloor, debug;
            if (version == 1)
            {
                clickThrough = (flags & 1) != 0;
                hideFloor = (flags & 8) != 0;
                debug = (flags & 32) != 0;
            }
            else
            {
                clickThrough = (flags & (1 << 1)) != 0;
                hideFloor = (flags & (1 << 2)) != 0;
                debug = (flags & (1 << 4)) != 0;
            }
            if (version >= 3) reader.ReadUInt32();
            reader.ReadInt32();
            var fontSize = reader.ReadInt32();
            var opacity = reader.ReadSingle();

            Config.MobInfoClickThrough = clickThrough;
            Config.HideFloorGuide = hideFloor;
            Config.MobInfoShowId = debug;
            Config.MobInfoFontSize = Math.Clamp(fontSize, Windows.MobInfoWindow.MinFontSize, Windows.MobInfoWindow.MaxFontSize);
            Config.MobInfoOpacity = float.IsFinite(opacity) ? Math.Clamp(opacity, 0f, 1f) : 1f;
            Finish(MonsterDexKey, "已從 MonsterDex 匯入 5 項設定（滑鼠穿透、樓層指南、編號、字級、不透明度）。");
        }
        catch (Exception e)
        {
            PluginLog.Warning(e, "[DeepDungeonLens] 匯入 MonsterDex 設定失敗");
            Report($"匯入 MonsterDex 設定失敗：{e.Message}");
        }
    }

    /// <summary>設定頁列上用：匯入過的來源與時間；沒匯入過回 null。</summary>
    public static string? MigratedSummary()
    {
        var m = Config.MigratedFrom;
        if (m.Count == 0) return null;
        return "已匯入：" + string.Join("、", m.Select(kv => $"{(kv.Key == MonsterDexKey ? "MonsterDex" : kv.Key)}（{kv.Value.ToLocalTime():yyyy-MM-dd HH:mm}）"));
    }

    private static byte[] ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    private static bool TryConvert(JsonElement v, Type t, out object? value)
    {
        value = null;
        if (t == typeof(bool) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) value = v.GetBoolean();
        else if (t == typeof(int) && v.TryGetInt32(out var i)) value = i;
        else if (t == typeof(uint) && v.TryGetUInt32(out var u)) value = u;
        else if (t == typeof(float) && v.ValueKind == JsonValueKind.Number) value = v.GetSingle();
        return value != null;
    }

    private static void Finish(string key, string message)
    {
        Config.MigratedFrom[key] = DateTime.UtcNow;
        Config.Save();
        Report(message);
    }

    private static void Report(string message)
    {
        PluginLog.Information($"[DeepDungeonLens] {message}");
        DeepDungeonUtil.PrintChatMessage(message);
    }
}
