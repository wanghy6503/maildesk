using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Sync;
using MailKit.Search;

namespace MailDesk.Infrastructure.RemoteSearch;

/// <summary>
/// 搜尋結果的檢視使用的遠端搜尋：本機查詢的第一頁完成之後，對範圍內每個帳號在伺服器上搜尋一次，把命中的郵件帶進本機
/// （本機沒有的以完整摘要抓取並寫入，只有標頭的下載內文）。帶進來的郵件經變更集讓本機查詢重新執行，結果仍然只由本機查詢產生。
/// </summary>
public interface IRemoteSearchService
{
    /// <summary>
    /// 開始一次遠端搜尋並立即返回；進度以 <paramref name="changed"/> 通知。在背景規劃與執行，帳號之間平行、帳號之內依序。
    /// </summary>
    /// <param name="view">搜尋的檢視（決定範圍與是否也搜尋垃圾桶與垃圾郵件）。</param>
    /// <param name="query">本機查詢解析出的有效語法樹。</param>
    /// <param name="culture">介面語言：與本機查詢一樣以它解析 <c>in:</c> 的角色名稱。</param>
    /// <param name="changed">
    /// 每個帳號的狀態改變時以全部帳號的狀態（依帳號排列）呼叫；可能在任何執行緒上呼叫，但不會同時呼叫兩次，
    /// 後一次一定是較新的狀態。搜尋釋放之後不再呼叫。處理常式不得同步等待釋放這個搜尋的執行緒。
    /// </param>
    /// <returns>這次搜尋；離開搜尋、範圍或查詢改變時釋放它，取消尚未完成的搜尋、抓取與下載（已寫入的郵件保留）。</returns>
    IRemoteSearch Start(MailboxView view, SearchNode query, CultureInfo culture, Action<IReadOnlyList<RemoteSearchStatus>> changed);
}

/// <summary>一次遠端搜尋。釋放之後不再通知、不再開始任何工作。</summary>
public interface IRemoteSearch : IDisposable
{
    /// <summary>
    /// 目前每個帳號的狀態，依帳號排列；可以在任何執行緒上讀取。規劃完成之前是空的。範圍外、或查詢不可能符合其郵件的帳號不列出。
    /// </summary>
    IReadOnlyList<RemoteSearchStatus> Statuses { get; }

    /// <summary>
    /// 「再找 200 封」：帳號的狀態有 <see cref="RemoteSearchStatus.HasMore"/> 而且沒有正在進行時，以同一個查詢的命中帶回下一段；
    /// 其他時候不做任何事。可以在任何執行緒上呼叫。
    /// </summary>
    void SearchMore(AccountId account);
}

/// <summary>在帳號的同步執行者上執行遠端搜尋的命令（同步執行者是唯一使用帳號命令連線的元件）。</summary>
public interface IRemoteSearchGateway
{
    /// <inheritdoc cref="IAccountSyncActor.SearchRemoteAsync" />
    /// <param name="account">帳號。</param>
    /// <param name="folder">被同步的資料夾。</param>
    /// <param name="query">搜尋條件。</param>
    /// <param name="cancellationToken">取消；只在命令開始之前有效。</param>
    Task<RemoteFolderHits> SearchAsync(AccountId account, FolderId folder, SearchQuery query, CancellationToken cancellationToken);

    /// <inheritdoc cref="IAccountSyncActor.BringInRemoteHitsAsync" />
    /// <param name="account">帳號。</param>
    /// <param name="folder">被同步的資料夾。</param>
    /// <param name="uidValidity">搜尋時的世代。</param>
    /// <param name="uids">要帶進本機的 UID。</param>
    /// <param name="cancellationToken">取消；只在命令開始之前有效。</param>
    Task<RemoteBringInResult> BringInAsync(AccountId account, FolderId folder, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken);
}

/// <summary>以同步的監督者找到帳號的執行者；帳號的執行者沒有在執行時以 <see cref="MailErrorException"/> 結束。</summary>
/// <param name="supervisor">同步的監督者。</param>
public sealed class SupervisorRemoteSearchGateway(MailSyncSupervisor supervisor) : IRemoteSearchGateway
{
    public Task<RemoteFolderHits> SearchAsync(AccountId account, FolderId folder, SearchQuery query, CancellationToken cancellationToken) =>
        supervisor.SearchRemoteAsync(account, folder, query, cancellationToken);

    public Task<RemoteBringInResult> BringInAsync(AccountId account, FolderId folder, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken) =>
        supervisor.BringInRemoteHitsAsync(account, folder, uidValidity, uids, cancellationToken);
}
