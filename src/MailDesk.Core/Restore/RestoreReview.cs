namespace MailDesk.Core.Restore;

/// <summary>恢復同步與遠端寫入時，還沒送到伺服器的郵件操作的處理方式。</summary>
public enum RestoreOperationsChoice
{
    /// <summary>
    /// 全部捨棄（預設）：取消等待中、送出中與等待目的地的操作，本機的顯示回到伺服器的狀態，與放棄失敗的操作相同。
    /// 原來的設定檔在備份之後可能已經做過這些變更，或伺服器上的郵件已經不同，所以預設不重播。
    /// </summary>
    Discard,

    /// <summary>保留：恢復之後由同步照常送到伺服器。</summary>
    Keep,
}

/// <summary>還原核對與需要處理中心使用的摘要。</summary>
/// <param name="Hold">還原後的暫停的狀態；不是由還原建立的設定檔是 <see cref="RestoreHoldState.NotRestored"/>。</param>
/// <param name="HeldSubmissions">
/// 還原時還沒寄出、等待使用者逐筆決定的寄送數（需要處理，原因是還原）。解除暫停不會寄出它們。
/// </param>
/// <param name="UnfinishedOperations">還沒送到伺服器的郵件操作數（等待中、送出中、等待目的地；失敗的不算）。</param>
public sealed record RestoreReviewSummary(RestoreHoldState Hold, int HeldSubmissions, int UnfinishedOperations);

/// <summary>
/// 還原核對：讀取還原後的暫停與待核對的項目，並在使用者核對之後恢復同步與遠端寫入。
/// 待寄的逐筆動作沿用 <see cref="Sending.ISubmissionCommands"/>；這裡只負責摘要與恢復。所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface IRestoreReview
{
    /// <summary>目前的摘要；讀取走唯讀連線。</summary>
    Task<RestoreReviewSummary> ReadSummaryAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 恢復同步與遠端寫入：依 <paramref name="operations"/> 處理還沒送到伺服器的郵件操作，並在同一個寫入交易中保存解除的時間，
    /// 交易提交之後才通知 <see cref="IRestoreHold"/> 的訂閱者（同步、寄送、規則、背景 AI 與 MCP 伺服器開始工作）。
    /// 解除之後不能再回到暫停。還原時還沒寄出的寄送不受影響，仍由使用者逐筆恢復。
    /// </summary>
    /// <param name="operations">還沒送到伺服器的郵件操作要捨棄或保留。</param>
    /// <param name="cancellationToken">寫入開始之前取消時不寫入。</param>
    /// <returns>這次解除了暫停時為真；不是由還原建立或已經解除時為假，不做任何事。</returns>
    /// <exception cref="Exception">寫入失敗時原樣擲出；這時操作沒有被捨棄，設定檔仍在暫停。</exception>
    Task<bool> ResumeAsync(RestoreOperationsChoice operations, CancellationToken cancellationToken);

    /// <summary>
    /// 摘要可能改變時引發：寄送改變、暫停解除。可能在任何執行緒上、短時間內多次引發；訂閱者再讀取，自行轉到介面執行緒並合併。
    /// </summary>
    event EventHandler? Changed;
}
