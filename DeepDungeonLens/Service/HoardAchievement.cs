using System;
using DeepDungeonLens.util;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace DeepDungeonLens.Service;

/// <summary>
/// 成就「埋藏的寶藏」的進度。不掛 hook：統計畫面打開時請求一次，之後每秒讀遊戲存下的回覆。
/// 遊戲只留「最後一次請求」的結果，所以對上成就編號才抄值；指標每次現取、不保存。只在繪製（主）執行緒呼叫。
/// </summary>
public sealed unsafe class HoardAchievement
{
    /// <summary>「埋藏的寶藏6」（20000 個）；同系列更後面的 3816 在台服是空列。</summary>
    public const uint AchievementId = 3184;

    private const long ReadIntervalMs = 1000;

    private long lastPollMs = long.MinValue / 2;
    private long lastReadMs = long.MinValue / 2;
    private ulong character;
    private bool wantRequest;

    /// <summary>null＝不明。</summary>
    public (uint Current, uint Max)? Progress { get; private set; }

    /// <summary>挖到新的寶藏後重問一次（畫面沒開就等下次打開）。</summary>
    public void MarkStale() => wantRequest = true;

    /// <summary>統計畫面每次繪製呼叫；隔了一秒以上才又被呼叫＝剛打開。</summary>
    public void Poll()
    {
        var now = Environment.TickCount64;
        if (now - lastPollMs > ReadIntervalMs)
        {
            wantRequest = true;
            lastReadMs = long.MinValue / 2;
        }

        lastPollMs = now;
        if (now - lastReadMs < ReadIntervalMs) return;
        lastReadMs = now;

        var who = PluginService.PlayerState.ContentId;
        if (who != character)
        {
            character = who;
            Progress = null;
            wantRequest = true;
        }

        if (who == 0 || !ClientState.IsLoggedIn) return;
        if (!GameFunctions.Resolved(Achievement.StaticAddressPointers.pInstance)) return;
        var achievement = Achievement.Instance();
        if (achievement == null) return;

        // 遊戲的成就視窗正在等它自己的回覆時先不問，免得互相蓋掉。
        if (wantRequest && achievement->ProgressRequestState != Achievement.AchievementState.Requested)
        {
            if (!GameFunctions.Resolved(Achievement.MemberFunctionPointers.RequestAchievementProgress)) return;
            wantRequest = false;
            achievement->RequestAchievementProgress(AchievementId);
            return;
        }

        if (achievement->ProgressRequestState == Achievement.AchievementState.Loaded
            && achievement->ProgressAchievementId == AchievementId && achievement->ProgressMax > 0)
            Progress = (achievement->ProgressCurrent, achievement->ProgressMax);
    }
}
