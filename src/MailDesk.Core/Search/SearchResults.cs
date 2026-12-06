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

/// <summary>搜尋結果的檢視的狀態快照。</summary>
/// <param name="Generation">產生這個狀態的查詢的世代編號（<see cref="IThreadListQuery.Generation"/>）；不是目前世代的狀態要丟棄。</param>
/// <param name="State">狀態。</param>
/// <param name="Parse">最近一次執行時的解析結果（修正與無效的詞項）；還沒有執行時為 <see langword="null"/>。</param>
/// <param name="Coverage">
/// 最近一次執行時計算的涵蓋範圍；開啟之後第一頁完成時與每次重新查詢時計算，載入更多不重新計算。
/// 還沒有執行、查詢無效或沒有完成時為 <see langword="null"/>。
/// </param>
public sealed record SearchListStatus(long Generation, SearchResultState State, SearchParseResult? Parse, SearchCoverage? Coverage);

/// <summary>
/// 搜尋結果的檢視（<see cref="MailboxView.IsSearch"/> 的檢視）的即時查詢：除了清單本身，另有狀態、修正、無效的原因與涵蓋範圍。
/// <see cref="IThreadListSource.Open"/> 為搜尋的檢視開啟的查詢實作這個介面。
/// </summary>
/// <remarks>
/// <para>
/// 第一次 <see cref="IThreadListQuery.LoadMoreAsync"/> 執行搜尋；查詢無效或超過時間預算時傳回空的一頁、沒有更多，
/// 狀態說明原因。載入的結果送達之前 <see cref="Status"/> 已經是這次執行的狀態，所以等待載入之後讀取它就是對應的狀態。
/// </para>
/// <para>
/// 之後的重新查詢（郵件新增、旗標或成員關係改變、索引補上的進度、簡繁通用的版本改變）可能改變狀態與涵蓋範圍，
/// 以 <see cref="StatusChanged"/> 通知，與 <see cref="IThreadListQuery.Changed"/> 依發生的順序送達。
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
}
