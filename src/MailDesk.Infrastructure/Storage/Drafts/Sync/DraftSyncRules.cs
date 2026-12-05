using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Storage.Drafts.Sync;

/// <summary>草稿同步遇到一個命令失敗時的處理方式。</summary>
public enum DraftSyncFailureHandling
{
    /// <summary>
    /// 帳號層級的狀況（網路、伺服器暫時無法服務、連線數上限、驗證、政策與憑證）：草稿不記失敗，交給同步執行者讓帳號離線、
    /// 恢復之後再試。
    /// </summary>
    Account,

    /// <summary>資料夾不存在：重新列出資料夾之後重試一次，仍失敗時同 <see cref="Retry"/>。</summary>
    FolderMissing,

    /// <summary>其他錯誤：記下原因，依 1、5、15 分鐘、之後每小時重試。</summary>
    Retry,
}

/// <summary>
/// 草稿資料夾中有別人的副本、或記錄的副本不見了時要做的事。
/// </summary>
public enum ServerChangeAction
{
    /// <summary>沒有需要處理的變化。</summary>
    None,

    /// <summary>採用別人的副本：它的內容成為草稿的新內容，伺服器副本改記為它。</summary>
    Adopt,

    /// <summary>衝突：別人的副本成為一份新的衝突副本，原本的草稿不變。</summary>
    Conflict,

    /// <summary>其他用戶端刪除了這份草稿：刪除本機草稿。</summary>
    DeleteLocal,

    /// <summary>清除伺服器副本的記錄，之後重新上傳。</summary>
    ClearRecord,
}

/// <summary>草稿同步的純規則：上傳的時機、失敗的分類與重試的間隔、伺服器上的變化的處理。只依參數判斷。</summary>
public static class DraftSyncRules
{
    /// <summary>撰寫檢視開著時，最後一次保存之後這麼久沒有新的保存才上傳。</summary>
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(30);

    /// <summary>上傳到伺服器的草稿副本記錄修訂的標頭。</summary>
    public const string RevisionHeader = "X-MailDesk-Draft-Revision";

    /// <summary>
    /// 墓碑刪除伺服器副本之後，已確認狀態過了這麼久（涵蓋好幾次完整的一輪與它們的存在核對）仍看得到它負責的副本時，再刪除一次
    /// （例如之後又出現了別人的副本）。比完整一輪的間隔長很多，伺服器不回報刪除的情形下也不會一直重複刪除。
    /// </summary>
    public static readonly TimeSpan RedeleteAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// 第 <paramref name="attempts"/> 次失敗之後到下一次嘗試的間隔：1、5、15 分鐘，之後每小時。
    /// </summary>
    /// <param name="attempts">連續失敗的次數，從 1 起算。</param>
    public static TimeSpan RetryDelay(int attempts)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempts);
        return attempts switch
        {
            1 => TimeSpan.FromMinutes(1),
            2 => TimeSpan.FromMinutes(5),
            3 => TimeSpan.FromMinutes(15),
            _ => TimeSpan.FromHours(1),
        };
    }

    /// <summary>一個命令的失敗怎麼處理。</summary>
    /// <param name="error">分類過的錯誤。</param>
    public static DraftSyncFailureHandling Classify(MailError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Reason switch
        {
            MailErrorReason.Unreachable
                or MailErrorReason.ConnectionLost
                or MailErrorReason.TimedOut
                or MailErrorReason.ServerUnavailable
                or MailErrorReason.TooManyConnections
                or MailErrorReason.CredentialRejected
                or MailErrorReason.AuthorizationRevoked
                or MailErrorReason.AuthorizationDenied
                or MailErrorReason.SecretUndecryptable
                or MailErrorReason.SecretMissing
                or MailErrorReason.ClientRegistrationInvalid
                or MailErrorReason.CertificateUntrusted
                or MailErrorReason.ProtocolDisabled
                or MailErrorReason.AppPasswordRequired
                or MailErrorReason.ScopeNotGranted => DraftSyncFailureHandling.Account,
            MailErrorReason.FolderMissing => DraftSyncFailureHandling.FolderMissing,
            _ => DraftSyncFailureHandling.Retry,
        };
    }

    /// <summary>
    /// 編輯中的草稿現在可以上傳：不是未修改、修訂大於已同步的修訂、不是上傳中或不支援、失敗的重試時間已到，
    /// 而且撰寫檢視已關閉，或最後一次保存已經超過 <see cref="QuietPeriod"/>。
    /// </summary>
    public static bool IsUploadDue(DraftSyncRow draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!draft.IsEditing || draft.Pristine || draft.Revision <= draft.SyncedRevision)
        {
            return false;
        }

        bool ready = draft.RemoteState switch
        {
            DraftSyncSql.Local or DraftSyncSql.Synced => true,
            DraftSyncSql.Failed => draft.NextAttemptAt is not { } next || next <= now.ToUnixTimeMilliseconds(),
            _ => false,
        };
        return ready && (!draft.IsOpen || draft.UpdatedAt + (long)QuietPeriod.TotalMilliseconds <= now.ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// 伺服器上的變化的處理（以已確認的狀態判斷）。別人的副本優先：已同步而且沒有開啟的草稿採用它，否則是衝突。
    /// 沒有別人的副本而記錄的副本不見了時：已同步、沒有開啟而且資料夾的世代沒有改變，表示其他用戶端刪除了它；
    /// 否則清除記錄、之後重新上傳。開啟中的草稿因此從不被伺服器上的內容覆寫或刪除。
    /// </summary>
    /// <param name="synced">修訂等於已同步的修訂。</param>
    /// <param name="open">撰寫檢視開著它。</param>
    /// <param name="others">別人的副本有幾份。</param>
    /// <param name="recorded">記錄的副本在已確認狀態中的情形。</param>
    public static ServerChangeAction Decide(bool synced, bool open, int others, RecordedCopyState recorded)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(others);
        if (others > 0)
        {
            return synced && !open ? ServerChangeAction.Adopt : ServerChangeAction.Conflict;
        }

        return recorded switch
        {
            RecordedCopyState.Gone when synced && !open => ServerChangeAction.DeleteLocal,
            RecordedCopyState.Gone or RecordedCopyState.Invalid => ServerChangeAction.ClearRecord,
            _ => ServerChangeAction.None,
        };
    }

    /// <summary>失敗要記下的類別與原因的名稱。</summary>
    public static DraftSyncFailure FailureOf(MailError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new DraftSyncFailure(error.Category.ToString(), error.Reason.ToString());
    }
}
