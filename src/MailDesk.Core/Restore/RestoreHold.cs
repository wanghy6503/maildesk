namespace MailDesk.Core.Restore;

/// <summary>備份的範圍。</summary>
public enum BackupScope
{
    /// <summary>設定與無法重新下載的資料：設定檔、郵件資料庫的快照，以及草稿、待寄與本機封存等不可回收的內容檔案。</summary>
    UserData,

    /// <summary>完整快照：再加上所有已下載的郵件內文與附件。</summary>
    FullSnapshot,
}

/// <summary>還原的來源：寫入還原的設定檔，顯示在還原核對與需要處理中心。</summary>
/// <param name="BackupCreatedAt">備份建立的時間。</param>
/// <param name="Scope">備份的範圍。</param>
/// <param name="AppVersion">建立備份的 MailDesk 版本。</param>
public sealed record RestoreOrigin(DateTimeOffset BackupCreatedAt, BackupScope Scope, string AppVersion);

/// <summary>還原後的暫停的狀態。</summary>
/// <param name="IsHeld">目前是否處於暫停。</param>
/// <param name="Origin">還原的來源；這個設定檔不是由還原建立時為 <see langword="null"/>。</param>
/// <param name="RestoredAt">還原完成的時間；不是由還原建立時為 <see langword="null"/>。</param>
/// <param name="ReleasedAt">使用者解除暫停的時間；尚未解除或不是由還原建立時為 <see langword="null"/>。</param>
public sealed record RestoreHoldState(bool IsHeld, RestoreOrigin? Origin, DateTimeOffset? RestoredAt, DateTimeOffset? ReleasedAt)
{
    /// <summary>不是由還原建立的設定檔：沒有暫停。</summary>
    public static RestoreHoldState NotRestored { get; } = new(false, null, null, null);
}

/// <summary>
/// 還原後的暫停：由備份還原的設定檔從第一次開啟起，在使用者核對並解除之前不得產生任何遠端副作用。
/// 同步不啟動、規則不執行、郵件操作的伺服器回寫、草稿上傳與寄件副本不執行、寄送不提交、背景 AI 與 MCP 伺服器不啟動。
/// 所有這些入口在開始工作之前檢查 <see cref="IsHeld"/>，並在解除時（<see cref="Subscribe"/>）開始。
/// </summary>
/// <remarks>
/// 狀態保存在郵件資料庫，重新啟動後仍然暫停；解除之後不能再回到暫停。重新登入帳號不會解除暫停。
/// 同一個執行個體可以由多個執行緒同時使用。
/// </remarks>
public interface IRestoreHold
{
    /// <summary>目前的狀態。</summary>
    RestoreHoldState State { get; }

    /// <summary>目前是否處於暫停；等同 <c>State.IsHeld</c>。</summary>
    bool IsHeld { get; }

    /// <summary>
    /// 訂閱狀態的改變（解除）。處理常式在任意執行緒上呼叫，必須立即返回；它擲出的例外記錄後忽略。釋放傳回值即取消訂閱。
    /// </summary>
    IDisposable Subscribe(Action<RestoreHoldState> handler);

    /// <summary>
    /// 使用者核對之後解除暫停：保存解除的時間（規則的「新到達」從這個時間起算），之後通知訂閱者。
    /// 已經解除或沒有暫停時不做任何事。保存失敗時擲出例外，狀態維持暫停。
    /// </summary>
    Task ReleaseAsync(CancellationToken cancellationToken = default);
}
