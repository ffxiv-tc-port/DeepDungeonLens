using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using DeepDungeonLens.Locations;
using DeepDungeonLens.Model;
using DeepDungeonLens.util;

namespace DeepDungeonLens.Service;

/// <summary>
/// 從 NecroLens／MonsterDex 的設定檔匯入設定。只在使用者按鈕時執行、只讀不寫舊檔（FileShare.ReadWrite，舊插件開著也能讀）。
/// NecroLens：同名同型別的屬性逐欄抄；MonsterDex：config.dat（v1～v4 二進位）裡與怪物資訊視窗相關的五項；
/// PalacePal：模式、陷阱／寶藏顯示、Palantir 匿名帳號（DPAPI 解開後用新熵重加密）、DefaultConfig.json 的顯示細項，與我方確認庫合併。
/// HoardFarm：三個累計數字，寫進 stats.json 的獨立區塊。
/// 重按：設定項目再抄一次（蓋過之後在這裡改的值）；位置點只補缺的、不會重複；已有的 Palantir 帳號不換。
/// </summary>
public static class LegacyImport
{
    private const string NecroLensKey = "NecroLens";
    private const string MonsterDexKey = "DeepDungeonDex";
    private const string PalacePalKey = "PalacePal";
    private const string PalacePalExportKey = "PalacePalExport";
    private const string HoardFarmKey = "HoardFarm";

    /// <summary>pp_sqlite_export.py 的輸出放在本插件設定資料夾的這個檔名。</summary>
    public const string PalacePalExportFile = "pp-sqlite-export.json";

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

            using var doc = ParseJson(path);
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

    public static void ImportPalacePal()
    {
        var dir = Path.Combine(ConfigDir, PalacePalKey);
        var main = Path.Combine(dir, "palace-pal.config.json");
        var extra = Path.Combine(dir, "DefaultConfig.json");
        var confirmed = Path.Combine(dir, ConfirmedLocationStore.FileName);
        try
        {
            if (!File.Exists(main) && !File.Exists(extra) && !File.Exists(confirmed))
            {
                Report("找不到 PalacePal 的設定檔，沒有匯入任何設定。");
                return;
            }

            var parts = new List<string>();
            int ok = 0, failed = 0;
            // 三個來源互不相依：一個讀不懂只記在結果裡，其餘照樣匯入。
            void Part(string file, string name, Action<string, List<string>> import)
            {
                if (!File.Exists(file)) return;
                try
                {
                    import(file, parts);
                    ok++;
                }
                catch (Exception e)
                {
                    failed++;
                    PluginLog.Warning(e, $"[DeepDungeonLens] 匯入 PalacePal 的{name}失敗");
                    parts.Add($"{name}匯入失敗（{e.Message}）");
                }
            }

            Part(main, "主設定", ImportPalacePalMain);
            Part(extra, "顯示細項", ImportPalacePalExtra);
            Part(confirmed, "我方確認庫", ImportPalacePalConfirmed);

            LocationsSvc.OnModeChanged();
            LocationsSvc.RebuildAllSnapshots();
            var summary = string.Join("；", parts) + "。";
            if (ok == 0) Report("匯入 PalacePal 失敗：" + summary);
            else Finish(PalacePalKey, (failed > 0 ? "已從 PalacePal 匯入一部分：" : "已從 PalacePal 匯入：") + summary);
        }
        catch (Exception e)
        {
            PluginLog.Warning(e, "[DeepDungeonLens] 匯入 PalacePal 設定失敗");
            Report($"匯入 PalacePal 設定失敗：{e.Message}");
        }
    }

    private static void ImportPalacePalConfirmed(string path, List<string> parts)
    {
        var (added, updated) = LocationsSvc.Confirmed.MergeFrom(ConfirmedLocationStore.ReadForImport(path));
        LocationsSvc.Confirmed.FlushIfDirty();
        parts.Add($"我方確認庫新增 {added} 點、更新 {updated} 點");
    }

    private static void ImportPalacePalMain(string path, List<string> parts)
    {
        using var doc = ParseJson(path);
        var root = doc.RootElement;
        int copied = 0;
        if (root.TryGetProperty("Mode", out var mode) && mode.TryGetInt32(out var m) && m is 1 or 2 &&
            !(root.TryGetProperty("FirstUse", out var first) && first.ValueKind == JsonValueKind.True))
        {
            Config.PalantirMode = m;
            copied++;
        }

        if (root.TryGetProperty("DeepDungeons", out var dd))
        {
            if (dd.TryGetProperty("Traps", out var t))
            {
                copied += Set(t, "Show", v => Config.LocTrapShow = v);
                copied += Set(t, "OnlyVisibleAfterPomander", v => Config.LocTrapOnlyVisibleAfterPomander = v);
                copied += Set(t, "Fill", v => Config.LocTrapFill = v);
            }

            if (dd.TryGetProperty("HoardCoffers", out var h))
            {
                copied += Set(h, "Show", v => Config.LocHoardShow = v);
                copied += Set(h, "OnlyVisibleAfterPomander", v => Config.LocHoardOnlyVisibleAfterPomander = v);
                copied += Set(h, "Fill", v => Config.LocHoardFill = v);
                if (h.TryGetProperty("Color", out var c) && c.TryGetUInt32(out var color))
                {
                    Config.LocHoardColor = color;
                    copied++;
                }
            }
        }

        parts.Add($"設定 {copied} 項");
        parts.Add(ImportPalantirAccount(root));
    }

    private static string ImportPalantirAccount(JsonElement root)
    {
        if (!root.TryGetProperty("Accounts", out var accounts) || accounts.ValueKind != JsonValueKind.Array)
            return "沒有 Palantir 帳號";

        if (Config.MigratedFrom.ContainsKey(PalacePalKey) && PalantirAccount.Read(Config) is { } current)
            return $"Palantir 匿名帳號維持現有的 {PalantirAccount.Partial(current)}";

        foreach (var a in accounts.EnumerateArray())
        {
            if (!a.TryGetProperty("Server", out var server) || server.GetString() != PalantirDownloader.Url) continue;
            try
            {
                int format = a.TryGetProperty("Format", out var f) && f.TryGetInt32(out var fv) ? fv : 0;
                string id = a.TryGetProperty("Id", out var idEl) ? idEl.GetString() ?? "" : "";
                Guid account;
                if (format == 2)
                {
                    byte[]? entropy = a.TryGetProperty("Entropy", out var e) && e.ValueKind == JsonValueKind.String
                                          ? e.GetBytesFromBase64()
                                          : null;
                    account = new Guid(Dpapi.Unprotect(Convert.FromBase64String(id), entropy));
                }
                else if (!Guid.TryParse(id, out account))
                    return "Palantir 帳號格式不認得，下次下載會建立新的匿名帳號";

                PalantirAccount.Write(Config, account);
                return $"Palantir 匿名帳號 {PalantirAccount.Partial(account)}";
            }
            catch (Exception e)
            {
                PluginLog.Information($"[DeepDungeonLens] PalacePal 的 Palantir 帳號解不開（{e.Message}），略過。");
                return "Palantir 帳號解不開，下次下載會建立新的匿名帳號";
            }
        }

        return "沒有 Palantir 帳號";
    }

    private static void ImportPalacePalExtra(string path, List<string> parts)
    {
        using var doc = ParseJson(path);
        var r = doc.RootElement;
        int copied = 0;
        if (r.TryGetProperty("TrapColor", out var tc) && TryVector4(tc, out var color))
        {
            Config.LocTrapColor = color;
            copied++;
        }

        copied += Set(r, "HideTrapsOnSafety", v => Config.HideTrapsOnSafety = v);
        copied += Set(r, "HideTrapsOnSight", v => Config.HideTrapsOnSight = v);
        copied += Set(r, "HideHoardOnIntuition", v => Config.HideHoardOnIntuition = v);
        copied += Set(r, "HideSteppedTraps", v => Config.HideSteppedTraps = v);
        copied += SetNumber(r, "UnconfirmedMarkerAlpha", v => Config.UnconfirmedMarkerAlpha = Math.Clamp((float)v, 0.05f, 1f));
        copied += SetNumber(r, "CommunityTrapThreshold", v => Config.CommunityTrapThreshold = Math.Clamp((int)v, 0, CommunityThreshold.Max));
        copied += SetNumber(r, "CommunityHoardThreshold", v => Config.CommunityHoardThreshold = Math.Clamp((int)v, 0, CommunityThreshold.Max));
        parts.Add($"顯示細項 {copied} 項");
    }

    /// <summary>匯入 pp_sqlite_export.py 從 PalacePal 舊資料庫匯出的檔（只收看過或本機來源的點）。</summary>
    public static void ImportPalacePalExport()
    {
        var path = Path.Combine(PluginInterface.GetPluginConfigDirectory(), PalacePalExportFile);
        try
        {
            if (!File.Exists(path))
            {
                Report($"找不到 {PalacePalExportFile}：這一步可以略過；要匯入舊資料庫，請先在電腦上用 pp_sqlite_export.py 把 palace-pal.data.sqlite3 轉成這個檔，放進 pluginConfigs 裡的 DeepDungeonLens 資料夾再按。");
                return;
            }

            var (added, seen, skipped) = LocationsSvc.Database.Import(LocationDatabase.ReadForImport(path));
            LocationsSvc.Database.FlushIfDirty();
            LocationsSvc.RebuildAllSnapshots();
            Finish(PalacePalExportKey, $"已匯入 PalacePal 舊資料庫：新增 {added} 點、標成看過 {seen} 點、略過 {skipped} 點（重複或沒看過的下載點）。");
        }
        catch (Exception e)
        {
            PluginLog.Warning(e, "[DeepDungeonLens] 匯入 PalacePal 舊資料庫失敗");
            Report($"匯入 PalacePal 舊資料庫失敗：{e.Message}");
        }
    }

    /// <summary>只搬三個累計數字；其餘都是自動流程的設定。重按＝取代，不累加。</summary>
    public static void ImportHoardFarm()
    {
        var path = Path.Combine(ConfigDir, "HoardFarm.json");
        try
        {
            if (!File.Exists(path))
            {
                Report("找不到 HoardFarm 的設定檔，沒有匯入任何統計。");
                return;
            }

            using var doc = ParseJson(path);
            var old = LegacyHoardFarmStats.Parse(doc.RootElement);
            if (!old.HasAny)
            {
                Report("HoardFarm 的設定檔裡沒有累計統計，沒有匯入。");
                return;
            }

            if (!RunStats.SetLegacyHoardFarm(old))
            {
                Report("匯入 HoardFarm 統計失敗：本插件的統計檔這次不能寫入，請重開插件後再按一次。");
                return;
            }

            static string N(int? v) => v?.ToString() ?? "沒搬到";
            Finish(HoardFarmKey, $"已從 HoardFarm 匯入累計統計：趟數 {N(old.Runs)}、找到 {N(old.FoundHoards)}、時間 " +
                                 $"{(old.Seconds is { } s ? TimeEstimate.Clock(s) : "沒搬到")}。在「統計」分頁單獨一行顯示。");
        }
        catch (Exception e)
        {
            PluginLog.Warning(e, "[DeepDungeonLens] 匯入 HoardFarm 統計失敗");
            Report($"匯入 HoardFarm 統計失敗：{e.Message}");
        }
    }

    private static int Set(JsonElement obj, string name, Action<bool> set)
    {
        if (!obj.TryGetProperty(name, out var v) || v.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return 0;
        set(v.GetBoolean());
        return 1;
    }

    private static int SetNumber(JsonElement obj, string name, Action<double> set)
    {
        if (!obj.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number || !double.IsFinite(v.GetDouble())) return 0;
        set(v.GetDouble());
        return 1;
    }

    /// <summary>EzConfig（Newtonsoft）寫的 Vector4 {"X","Y","Z","W"}（RGBA 0～1）轉 ImGui 的 ABGR uint。</summary>
    private static bool TryVector4(JsonElement v, out uint color)
    {
        color = 0;
        if (v.ValueKind != JsonValueKind.Object) return false;
        float C(string n) => v.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.Number
                                 ? Math.Clamp(x.GetSingle(), 0f, 1f)
                                 : float.NaN;
        float r = C("X"), g = C("Y"), b = C("Z"), a = C("W");
        if (float.IsNaN(r) || float.IsNaN(g) || float.IsNaN(b) || float.IsNaN(a)) return false;
        static uint B(float f) => (uint)MathF.Round(f * 255f);
        color = (B(a) << 24) | (B(b) << 16) | (B(g) << 8) | B(r);
        return true;
    }

    /// <summary>設定頁列上用：匯入過的來源與時間；沒匯入過回 null。</summary>
    public static string? MigratedSummary()
    {
        var m = Config.MigratedFrom;
        if (m.Count == 0) return null;
        return "已匯入：" + string.Join("、", m.Select(kv => $"{(kv.Key == MonsterDexKey ? "MonsterDex" : kv.Key == PalacePalExportKey ? "PalacePal 舊資料庫" : kv.Key)}（{kv.Value.ToLocalTime():yyyy-MM-dd HH:mm}）"));
    }

    /// <summary>去 BOM 不可移進 <see cref="ReadShared"/>：MonsterDex 的二進位設定也用它讀。</summary>
    private static JsonDocument ParseJson(string path) => JsonBytes.Parse(ReadShared(path));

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
