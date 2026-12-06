using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailKit.Search;

namespace MailDesk.Infrastructure.Sync;

/// <summary>下載工作的優先級。</summary>
public enum DownloadPriority
{
    /// <summary>使用者開啟討論串時的內文與內嵌部分，或使用者開啟、儲存、匯出的附件與原始內容。</summary>
    Interactive = 0,

    /// <summary>背景的預抓。</summary>
    Prefetch = 1,
}

/// <summary>
/// 一個帳號的同步執行者，由監督者建立、執行與停止；<see cref="RunAsync"/> 結束之後由監督者釋放。所有其他方法都可以從任何執行緒呼叫。
/// </summary>
public interface IAccountSyncActor : IAsyncDisposable
{
    /// <summary>
    /// 執行同步迴圈直到 <paramref name="stopToken"/> 被取消：取消後不再開始新的步驟，IDLE 以 DONE 結束，連線在 2 秒內登出，
    /// 已排入寫入者的寫入照常完成，然後正常返回。擲出例外表示未預期的錯誤，由監督者記錄後重新啟動。
    /// </summary>
    Task RunAsync(CancellationToken stopToken);

    /// <summary>使用者要求立即同步。</summary>
    void SyncNow();

    /// <summary>使用者要求重試：重設退避，捨棄連線，回到連線中（也離開需要處理等狀態）。</summary>
    void Retry();

    /// <summary>連線設定、機密或放行的憑證改變：重新讀取設定，重設退避並重新連線（也離開需要設定、需要重新授權等狀態）。</summary>
    void SettingsChanged();

    /// <summary>系統從睡眠恢復或網路恢復：重設退避並捨棄可能已失效的連線；需要使用者處理的狀態不變。</summary>
    void ConnectionsMayBeStale();

    /// <summary>
    /// 寄送的 SMTP 驗證被拒而重試已經用完，或寄信的憑證無法取得：與同步自己遇到同一個錯誤時一樣，依錯誤進入需要重新授權、
    /// 需要設定或需要處理，捨棄連線，直到使用者完成對應的動作。已經需要使用者處理，或錯誤不是這幾種時不做任何事。
    /// </summary>
    /// <param name="failure">分類過的驗證錯誤。</param>
    void OutgoingAuthenticationFailed(MailError failure);

    /// <summary>
    /// 請執行者在下一個步驟之間（或等待中時立即）執行寄出類工作（草稿同步、寄件副本），例如草稿保存、捨棄或寄送成功之後。
    /// 帳號沒有連上伺服器時，要求留到恢復連線之後；沒有登錄任何寄出類工作時不做任何事。
    /// </summary>
    void WakeOutbound();

    /// <summary>
    /// 在下載連線上執行一個下載工作：依優先級排隊，同一優先級依排入的順序；下載連線需要時建立、閒置 5 分鐘後關閉。
    /// 伺服器因連線數上限拒絕下載連線時，改在命令連線上、同步的步驟之間執行。
    /// </summary>
    /// <param name="priority">優先級。</param>
    /// <param name="work">
    /// 下載工作：以傳入的連線開啟資料夾（<see cref="ImapSession.ExamineAsync"/>）並下載（<see cref="ImapSession.DownloadAsync"/>）。
    /// 連線不屬於工作：不要登出或釋放它，工作結束後也不再使用它。
    /// </param>
    /// <param name="cancellationToken">取消；工作開始之前取消時不執行，進行中取消會中斷該連線的命令。</param>
    /// <returns>工作的結果；工作的例外原樣交給呼叫端。無法建立連線時擲出 <see cref="Core.Accounts.MailErrorException"/>。</returns>
    Task<T> RunDownloadAsync<T>(DownloadPriority priority, Func<ImapSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken);

    /// <summary>
    /// 在命令連線上立即執行一個資料夾命令（建立、更名、刪除），排在操作日誌之後、同步的步驟之前；
    /// 排入的命令依順序執行。使用者在等結果，所以它優先於背景的下載與同步。
    /// </summary>
    /// <param name="command">
    /// 要送出的命令；以傳入的連線執行（<see cref="ImapSession.CreateFolderAsync"/> 等）。
    /// 連線不屬於它：不要登出或釋放它，命令結束後也不再使用它。
    /// </param>
    /// <param name="cancellationToken">取消；命令開始之前取消時不執行，進行中取消會中斷該連線的命令。</param>
    /// <returns>
    /// 命令的結果；命令的例外原樣交給呼叫端。帳號目前沒有連上伺服器（離線、需要使用者處理、正在退避）時，
    /// 命令不送出，以 <see cref="Core.Accounts.MailErrorException"/> 結束。命令失敗時執行者排定重新列出資料夾，
    /// 結果不明的情形因此由下一次 LIST 決定實際的狀態，不自動重做。
    /// </returns>
    Task<T> RunFolderCommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken);

    /// <summary>
    /// 遠端搜尋：在命令連線上開啟資料夾並以 <paramref name="query"/> 搜尋 UID。依排入的順序執行，排在資料夾命令與命令連線上的下載之後、
    /// 同步的步驟之前，完整的一輪中也在步驟之間執行；每件工作只有一個搜尋命令，所以不會讓同步等太久。
    /// </summary>
    /// <param name="folder">被同步的資料夾。</param>
    /// <param name="query">搜尋條件（見 <see cref="ImapSession.SearchAsync(SearchQuery, CancellationToken)"/>）。</param>
    /// <param name="cancellationToken">取消；只在工作開始之前有效，已經送出的命令照常完成（中斷命令會讓命令連線斷線）。</param>
    /// <returns>
    /// 符合的 UID；資料夾的世代與同步檢查點不同或還沒有檢查點時是空的。命令失敗時以 <see cref="Core.Accounts.MailErrorException"/> 結束
    /// （伺服器不支援 UTF-8 字元集時帶有 <c>[BADCHARSET]</c> 回應碼）；帳號目前沒有連上伺服器時不送出，同樣以它結束；
    /// 資料夾不在列出的結果中時是 <see cref="Core.Accounts.MailErrorReason.FolderMissing"/>。
    /// </returns>
    Task<RemoteFolderHits> SearchRemoteAsync(FolderId folder, SearchQuery query, CancellationToken cancellationToken) =>
        Task.FromException<RemoteFolderHits>(new NotSupportedException("This sync actor does not run remote searches."));

    /// <summary>
    /// 遠端搜尋：把命中的 UID 帶進本機。本機已有副本的不動，其餘以完整摘要抓取（一個命令），經同步的寫入路徑寫入，不改變同步檢查點；
    /// 之後回補看到同一個 UID 時以識別鍵找回同一封郵件。排程與失敗的方式與 <see cref="SearchRemoteAsync"/> 相同。
    /// </summary>
    /// <param name="folder">被同步的資料夾。</param>
    /// <param name="uidValidity">搜尋時的世代（<see cref="RemoteFolderHits.UidValidity"/>）；與現在的世代或檢查點不同時不做任何事。</param>
    /// <param name="uids">要帶進本機的 UID。</param>
    /// <param name="cancellationToken">取消；只在工作開始之前有效。</param>
    /// <returns>現在本機有副本的郵件與這次寫入的郵件；內文由呼叫端另外以按需的下載取得。</returns>
    Task<RemoteBringInResult> BringInRemoteHitsAsync(FolderId folder, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken) =>
        Task.FromException<RemoteBringInResult>(new NotSupportedException("This sync actor does not run remote searches."));
}

/// <summary>建立一個帳號的同步執行者。</summary>
/// <param name="account">帳號。</param>
/// <param name="publish">發布帳號狀態的改變；在執行者的執行緒上依序呼叫。</param>
public delegate IAccountSyncActor AccountSyncActorFactory(AccountId account, Action<AccountSyncStatus> publish);
