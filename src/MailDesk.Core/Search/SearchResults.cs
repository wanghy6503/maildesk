using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Search;

/// <summary>搜尋結果的檢視目前的狀態。</summary>
public enum SearchResultState
{
    /// <summary>正在搜尋第一頁（開啟之後、或沒有時間預算地重新執行時）。</summary>
    Searching,

    /// <summary>查詢已經執行，清單中的就是結果（可能是空的）。</summary>
    Completed,

    /// <summary>查詢有無效的詞項，沒有執行；原因在 <see cref="SearchListStatus.Parse"/> 的 <see cref="SearchParseResult.Errors"/>。</summary>
    Invalid,

    /// <summary>
    /// 第一頁超過時間預算而被取消，清單是空的但不代表沒有結果；
    /// 以 <see cref="ISearchThreadListQuery.DisableTimeBudget"/> 之後再載入，就是不設預算地重新執行。
    /// </summary>
    Incomplete,
}

/// <summary>
/// 本機搜尋看到了什麼。數字以範圍與結構化條件（位置、狀態、時間、大小、帳號）計算，不含全文條件：
/// 文字與欄位詞項視為不加限制，所以是結果可能出自的郵件數。
/// </summary>
/// <param name="MessageCount">範圍內參與搜尋的郵件數（存在、不是被取代的草稿伺服器副本，依查詢排除只在垃圾桶或垃圾郵件的郵件）。</param>
/// <param name="IndexedBodyCount">其中內文已經索引的郵件數；其餘的郵件只有標頭（主旨、寄件者、收件者、附件檔名）可以搜尋。</param>
/// <param name="AccountsWithIncompleteBackfill">範圍內較舊的郵件尚未同步（回補尚未完成或還沒有開始同步）的帳號。</param>
/// <param name="IndexProgress">全文索引的補上進度；正在補上時部分郵件可能還找不到。</param>
public sealed record SearchCoverage(
    int MessageCount,
    int IndexedBodyCount,
    IReadOnlyList<AccountId> AccountsWithIncompleteBackfill,
    SearchIndexProgress IndexProgress)
{
    public bool Equals(SearchCoverage? other) =>
        other is not null
        && MessageCount == other.MessageCount
        && IndexedBodyCount == other.IndexedBodyCount
        && IndexProgress == other.IndexProgress
        && AccountsWithIncompleteBackfill.SequenceEqual(other.AccountsWithIncompleteBackfill);

    public override int GetHashCode() => HashCode.Combine(MessageCount, IndexedBodyCount, IndexProgress, AccountsWithIncompleteBackfill.Count);
}

/// <summary>一個帳號的遠端搜尋進行到哪裡。</summary>
public enum RemoteSearchState
{
    /// <summary>沒有執行；原因在 <see cref="RemoteSearchStatus.Reason"/>。</summary>
    NotRun,

    /// <summary>正在伺服器上搜尋，或正在抓取命中的郵件。</summary>
    Searching,

    /// <summary>已完成；帶回的郵件經變更集成為本機的結果。</summary>
    Completed,
}

/// <summary>遠端搜尋沒有執行或沒有完成的原因。</summary>
public enum RemoteSearchReason
{
    None,

    /// <summary>查詢只有位置、狀態、時間等條件，由本機回答。</summary>
    LocalConditionsOnly,

    /// <summary>帳號需要連線（離線、等待重新連線）。</summary>
    NeedsConnection,

    /// <summary>帳號沒有在同步（停用、需要重新授權、需要處理）。</summary>
    NotSyncing,

    /// <summary>伺服器不支援這個查詢需要的搜尋（例如不支援 UTF-8 字元集）。</summary>
    NotSupported,

    /// <summary>搜尋或抓取失敗；本機的結果不受影響。</summary>
    Failed,
}

/// <summary>一個帳號的遠端搜尋狀態。</summary>
/// <param name="Account">帳號。</param>
/// <param name="State">進行到哪裡。</param>
/// <param name="Fetched">這次查詢已經帶回本機（抓取摘要或下載內文）的郵件數。</param>
/// <param name="HasMore">伺服器上還有更多符合的郵件沒有帶回（每次最多帶回 200 封）。</param>
/// <param name="Reason">沒有執行或失敗的原因；其他時候是 <see cref="RemoteSearchReason.None"/>。</param>
public sealed record RemoteSearchStatus(AccountId Account, RemoteSearchState State, int Fetched, bool HasMore, RemoteSearchReason Reason);

/// <summary>搜尋結果的檢視的狀態快照。</summary>
/// <param name="Generation">產生這個狀態的查詢的世代編號（<see cref="IThreadListQuery.Generation"/>）；不是目前世代的狀態要丟棄。</param>
/// <param name="State">狀態。</param>
/// <param name="Parse">最近一次執行時的解析結果（修正與無效的詞項）；還沒有執行時為 <see langword="null"/>。</param>
/// <param name="Coverage">
/// 最近一次計算的涵蓋範圍；開啟之後第一頁完成時與每次重新查詢時計算，載入更多不重新計算。
/// 計算要讀範圍內所有的郵件，結果不等它：狀態已經完成而它還沒算好時，第一頁之後是 <see langword="null"/>、
/// 重新查詢之後是上一次的涵蓋範圍，算好之後以 <see cref="ISearchThreadListQuery.StatusChanged"/> 通知。
/// 還沒有執行、查詢無效或沒有完成時為 <see langword="null"/>。
/// </param>
public sealed record SearchListStatus(long Generation, SearchResultState State, SearchParseResult? Parse, SearchCoverage? Coverage)
{
    /// <summary>範圍內每個帳號的遠端搜尋狀態，依帳號排列；還沒有要求遠端搜尋時是空的。</summary>
    public IReadOnlyList<RemoteSearchStatus> Remote { get; init; } = [];
}

/// <summary>
/// 搜尋結果的檢視（<see cref="MailboxView.IsSearch"/> 的檢視）的即時查詢：除了清單本身，另有狀態、修正、無效的原因與涵蓋範圍。
/// <see cref="IThreadListSource.Open"/> 為搜尋的檢視開啟的查詢實作這個介面。
/// </summary>
/// <remarks>
/// <para>
/// 第一次 <see cref="IThreadListQuery.LoadMoreAsync"/> 執行搜尋；查詢無效或超過時間預算時傳回空的一頁、沒有更多，
/// 狀態說明原因。載入的結果送達之前 <see cref="Status"/> 已經是這次執行的狀態（完成、無效或沒有完成，以及解析結果），
/// 所以等待載入之後讀取它就是對應的狀態；涵蓋範圍可能在那之後才算好（見 <see cref="SearchListStatus.Coverage"/>）。
/// </para>
/// <para>
/// 之後的重新查詢（郵件新增、旗標或成員關係改變、索引補上的進度、簡繁通用的版本改變）可能改變狀態與涵蓋範圍，
/// 以 <see cref="StatusChanged"/> 通知，與 <see cref="IThreadListQuery.Changed"/> 依發生的順序送達；
/// 另外算好的涵蓋範圍也以它通知，送達的時間與清單的變動無關。
/// </para>
/// </remarks>
public interface ISearchThreadListQuery : IThreadListQuery
{
    /// <summary>目前的狀態；可以在任何執行緒上讀取。開啟之後、第一次載入完成之前是 <see cref="SearchResultState.Searching"/>。</summary>
    SearchListStatus Status { get; }

    /// <summary>
    /// <see cref="Status"/> 改變時引發，參數是新的狀態。可能在任何執行緒上引發；查詢釋放之後不再引發。
    /// </summary>
    event EventHandler<SearchListStatus>? StatusChanged;

    /// <summary>
    /// 之後的第一頁不設時間預算（「繼續搜尋」）：狀態是 <see cref="SearchResultState.Incomplete"/> 時，
    /// 呼叫這個方法後再呼叫 <see cref="IThreadListQuery.LoadMoreAsync"/> 就是不設預算地重新執行同一個查詢。
    /// </summary>
    void DisableTimeBudget();

    /// <summary>
    /// 在伺服器上再找下一段（「再找 200 封」）：<paramref name="account"/> 的遠端狀態有 <see cref="RemoteSearchStatus.HasMore"/> 時，
    /// 以同一個查詢帶回下一段命中；沒有遠端搜尋或沒有更多時不做任何事。進度以 <see cref="StatusChanged"/> 通知。
    /// </summary>
    void SearchServerForMore(AccountId account)
    {
    }
}
