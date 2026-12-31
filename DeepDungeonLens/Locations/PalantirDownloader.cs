using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using DeepDungeonLens.Locations.Palantir;
using DeepDungeonLens.Model;

namespace DeepDungeonLens.Locations;

// DD-07 Palantir 下載（改寫自 PalacePal（AGPL-3.0）Net/RemoteApi*.cs、ServerConnectionGate.cs，有修改）。
// 本檔假設與契約：
// - 只下載。送到伺服器的只有 PalantirClient 的 GET /metadata、POST /auth（匿名帳號）、hub 協商與 Subscribe；沒有任何上傳路徑。
// - Start／TryDequeue／帳號讀寫只在 framework 執行緒；下載在背景，結果（含要換存的帳號、要印的聊天提示）經佇列交回。
// - 失敗後 10 分鐘內不自動重試（手動「測試連線」照樣立刻試）；同一段連續失敗只寫一次 Warning、整個工作階段只提示一次聊天。

internal enum PalantirMode
{
    /// <summary>還沒選：不連線，設定頁列上顯示提示。</summary>
    Unset = 0,
    OnlineDownloadOnly = 1,
    Offline = 2,
}

internal enum EServerState
{
    NotAttempted,
    Connected,
    Unreachable,
}

/// <summary>不可變快照：背景整份替換，繪製執行緒只讀參考。</summary>
internal sealed record ServerStatus(EServerState State, DateTime? LastAttemptUtc, string? Reason, DateTime? RetryAfterUtc)
{
    public static readonly ServerStatus Initial = new(EServerState.NotAttempted, null, null, null);
}

internal sealed record PalantirDownloadResult(
    ushort Territory,
    bool Success,
    List<PersistentLocation> Locations,
    Guid? NewAccountId,
    bool AccountReplaced,
    string? ChatNotice);

internal sealed class PalantirDownloader : IDisposable
{
    public const string Url = "https://palantir.puni.sh";

    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Backoff = TimeSpan.FromMinutes(10);

    private readonly PalantirClient client = new(Url);
    private readonly CancellationTokenSource disposeCts = new();
    private readonly ConcurrentQueue<PalantirDownloadResult> results = new();
    private readonly object gateLock = new();
    private bool inFailureStreak;
    private int chatWarned;
    private volatile ServerStatus status = ServerStatus.Initial;

    public ServerStatus Status => status;

    public bool ShouldSkipAutomaticAttempt()
    {
        var s = status;
        return s.State == EServerState.Unreachable && s.RetryAfterUtc is { } until && DateTime.UtcNow < until;
    }

    public bool TryDequeue(out PalantirDownloadResult result) => results.TryDequeue(out result!);

    /// <summary>framework 執行緒呼叫；<paramref name="storedAccount"/> 是設定裡已存的匿名帳號（解不開＝null）。</summary>
    public void Start(ushort territory, Guid? storedAccount)
    {
        var token = disposeCts.Token;
        PluginLog.Information($"[DeepDungeonLens] 從 Palantir 下載區域 {territory} 的陷阱與寶藏位置（只下載）。");
        _ = Task.Run(async () =>
        {
            try
            {
                results.Enqueue(await DownloadAsync(territory, storedAccount, token).ConfigureAwait(false));
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                PluginLog.Warning(e, $"[DeepDungeonLens] Palantir 下載區域 {territory} 時發生未預期的例外");
                results.Enqueue(new PalantirDownloadResult(territory, false, new(), null, false, null));
            }
            catch
            {
                // 卸載中被取消：不再交回結果。
            }
        }, token);
    }

    private async Task<PalantirDownloadResult> DownloadAsync(ushort territory, Guid? storedAccount, CancellationToken ct)
    {
        IReadOnlyList<PalantirMarker> markers = Array.Empty<PalantirMarker>();
        PalantirAuthResponse? auth = null;
        string? failure = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(DownloadTimeout);
            try
            {
                await client.GetMetadataAsync(cts.Token).ConfigureAwait(false);
                auth = await client.AuthenticateAsync(storedAccount, cts.Token).ConfigureAwait(false);
                markers = await client.SubscribeAsync(territory, auth.Token, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && cts.IsCancellationRequested)
            {
                failure = $"逾時（{(int)DownloadTimeout.TotalSeconds} 秒）";
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            failure = e.Message;
        }

        if (failure != null)
        {
            string? chat = RecordFailure(failure, automatic: true);
            return new PalantirDownloadResult(territory, false, new(), null, false, chat);
        }

        RecordSuccess();
        var locations = ToLocations(markers, territory, out int traps, out int hoards);
        PluginLog.Information($"[DeepDungeonLens] Palantir 區域 {territory}：收到 {markers.Count} 筆，採用陷阱 {traps}、寶藏 {hoards}（其餘類型或座標不合的略過）。");
        Guid? newAccount = auth != null && auth.AccountId != storedAccount ? auth.AccountId : null;
        return new PalantirDownloadResult(territory, true, locations, newAccount, storedAccount != null, null);
    }

    internal static List<PersistentLocation> ToLocations(IReadOnlyList<PalantirMarker> markers, ushort territory,
        out int traps, out int hoards)
    {
        traps = hoards = 0;
        var list = new List<PersistentLocation>(markers.Count);
        foreach (var m in markers)
        {
            if (m.Territory != territory || !PalantirProtocol.IsValidPosition(m.X, m.Y, m.Z))
                continue;

            ELocationType type;
            if (m.Type == PalantirProtocol.Trap) { type = ELocationType.Trap; traps++; }
            else if (m.Type == PalantirProtocol.Hoard) { type = ELocationType.Hoard; hoards++; }
            else continue;

            list.Add(new PersistentLocation
            {
                Type = type,
                Position = new Vector3(m.X, m.Y, m.Z),
                Source = ELocationSource.Download,
                CommunityConfirmations = Math.Max(0, m.Confirmations),
            });
        }

        return list;
    }

    /// <summary>設定頁「測試連線」：只 GET /metadata。回傳給使用者看的一行結果。</summary>
    public async Task<string> TestConnectionAsync()
    {
        var ct = disposeCts.Token;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(client.RequestTimeout);
            var metadata = await client.GetMetadataAsync(cts.Token).ConfigureAwait(false);
            RecordSuccess();
            PluginLog.Information($"[DeepDungeonLens] 手動測試連線 {Url}：OK {metadata.Name}（只 GET /metadata）");
            return $"連線成功：{metadata.Name}";
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            string reason = e is OperationCanceledException ? $"逾時（{(int)client.RequestTimeout.TotalSeconds} 秒）" : e.Message;
            RecordFailure(reason, automatic: false);
            PluginLog.Information($"[DeepDungeonLens] 手動測試連線 {Url}：失敗 {reason}（只 GET /metadata）");
            return $"連線失敗：{reason}";
        }
    }

    /// <returns>要在 framework 執行緒印的聊天提示；不用印回 null。</returns>
    private string? RecordFailure(string reason, bool automatic)
    {
        bool newStreak;
        lock (gateLock)
        {
            var now = DateTime.UtcNow;
            newStreak = !inFailureStreak;
            inFailureStreak = true;
            status = new ServerStatus(EServerState.Unreachable, now, reason, now + Backoff);
        }

        if (!newStreak) return null;
        PluginLog.Warning($"[DeepDungeonLens] 連不上社群伺服器 {Url}：{reason}。只顯示本機記錄的陷阱與寶藏，{Backoff.TotalMinutes:F0} 分鐘內不自動重試（設定頁「測試連線」會立刻重試）。");
        return automatic && Interlocked.Exchange(ref chatWarned, 1) == 0
                   ? "連不上社群伺服器，只會顯示你自己記錄到的陷阱與寶藏位置。詳情請看設定的「陷阱與寶藏」分頁。"
                   : null;
    }

    private void RecordSuccess()
    {
        bool recovered;
        lock (gateLock)
        {
            recovered = inFailureStreak;
            inFailureStreak = false;
            status = new ServerStatus(EServerState.Connected, DateTime.UtcNow, null, null);
        }

        if (recovered)
            PluginLog.Information($"[DeepDungeonLens] 社群伺服器 {Url} 恢復連線。");
    }

    /// <summary>只在插件卸載時呼叫：client 沒有重建路徑。</summary>
    public void Dispose()
    {
        disposeCts.Cancel();
        client.Dispose();
        disposeCts.Dispose();
    }
}

/// <summary>Palantir 匿名帳號存在本插件設定；DPAPI（目前使用者）加密，加密失敗才存明文（同 PalacePal 的退路）。只在 framework 執行緒呼叫。</summary>
internal static class PalantirAccount
{
    private const string DpapiPrefix = "d:";
    private const string PlainPrefix = "u:";

    public static Guid? Read(Configuration config)
    {
        var stored = config.PalantirAccount;
        if (string.IsNullOrEmpty(stored)) return null;
        try
        {
            if (stored.StartsWith(PlainPrefix, StringComparison.Ordinal))
                return Guid.TryParse(stored.AsSpan(PlainPrefix.Length), out var g) ? g : null;
            if (stored.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                byte[]? entropy = string.IsNullOrEmpty(config.PalantirAccountEntropy)
                                      ? null
                                      : Convert.FromBase64String(config.PalantirAccountEntropy);
                return new Guid(Dpapi.Unprotect(Convert.FromBase64String(stored[DpapiPrefix.Length..]), entropy));
            }
        }
        catch (Exception e)
        {
            PluginLog.Information($"[DeepDungeonLens] Palantir 匿名帳號解不開（{e.Message}），下次下載會請伺服器建一個新的。");
        }

        return null;
    }

    public static void Write(Configuration config, Guid account)
    {
        try
        {
            byte[] entropy = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
            config.PalantirAccount = DpapiPrefix + Convert.ToBase64String(Dpapi.Protect(account.ToByteArray(), entropy));
            config.PalantirAccountEntropy = Convert.ToBase64String(entropy);
        }
        catch (Exception e)
        {
            PluginLog.Information($"[DeepDungeonLens] DPAPI 加密失敗（{e.Message}），Palantir 匿名帳號改存明文。");
            config.PalantirAccount = PlainPrefix + account.ToString("D");
            config.PalantirAccountEntropy = null;
        }
    }

    /// <summary>短識別碼（前 8 碼），log 用；不印完整帳號。</summary>
    public static string Partial(Guid id) => id.ToString("N")[..8];
}
