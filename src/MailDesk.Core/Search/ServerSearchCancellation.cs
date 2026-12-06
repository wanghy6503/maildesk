namespace MailDesk.Core.Search;

/// <summary>
/// 可以只取消遠端搜尋的搜尋查詢（說明列的「取消」）：<see cref="ISearchThreadListQuery"/> 的實作可以另外實作這個介面。
/// 沒有實作時，介面不提供取消遠端搜尋的動作；離開搜尋、範圍或查詢改變時遠端搜尋照樣隨查詢的釋放取消。
/// </summary>
public interface IServerSearchCancellation
{
    /// <summary>
    /// 取消尚未完成的遠端搜尋與它要求的抓取與下載；已經帶回的郵件保留，本機的結果不受影響。
    /// 被取消的帳號的狀態改為 <see cref="RemoteSearchState.NotRun"/>、原因 <see cref="RemoteSearchReason.None"/>，
    /// 以 <see cref="ISearchThreadListQuery.StatusChanged"/> 通知。沒有進行中的遠端搜尋時不做任何事。
    /// </summary>
    void CancelServerSearch();
}
