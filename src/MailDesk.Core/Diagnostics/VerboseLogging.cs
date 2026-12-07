namespace MailDesk.Core.Diagnostics;

/// <summary>
/// 詳細記錄：開啟後的一段時間內日誌也記錄偵錯層級（仍經過遮罩），時間到自動恢復。結束時間保存在設定檔，
/// 應用程式在時限內重新啟動時仍然有效。整個應用程式一個。
/// </summary>
/// <remarks>
/// 只切換日誌的層級；同步與寄送沒有額外的協定層級記錄。成員可以在任何執行緒上使用。
/// </remarks>
public interface IVerboseLogging
{
    /// <summary>詳細記錄的結束時間；沒有開啟時為 <see langword="null"/>。</summary>
    DateTimeOffset? ActiveUntil { get; }

    /// <summary>開啟、關閉或時間到自動關閉之後引發，在改變狀態的那個執行緒上（時間到時是計時器的執行緒）。</summary>
    event EventHandler? Changed;

    /// <summary>從現在起開啟 <see cref="VerboseLoggingPeriod.Duration"/>；已經開啟時重新計算結束時間。保存失敗時擲出例外，狀態不變。</summary>
    void Enable();

    /// <summary>立即恢復一般的層級；沒有開啟時不做任何事。保存失敗時擲出例外，狀態不變。</summary>
    void Disable();
}

/// <summary>詳細記錄開啟一次持續的時間。</summary>
public static class VerboseLoggingPeriod
{
    public static TimeSpan Duration { get; } = TimeSpan.FromMinutes(30);
}
