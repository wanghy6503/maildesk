namespace MailDesk.Core.Maintenance;

/// <summary>內容檔案區中一個類別的檔案數與大小。</summary>
/// <param name="Files">檔案數。</param>
/// <param name="Bytes">檔案合計的位元組數。</param>
public readonly record struct ContentUsage(int Files, long Bytes);

/// <summary>
/// 這個設定檔使用的磁碟空間。郵件資料庫是一個數字；全文索引與 AI 結果快取都存在郵件資料庫之中，
/// 所以它們是資料庫大小的一部分，不另外相加。內容檔案區的每個檔案只歸入一個類別：
/// 被任何不可回收的來源參照的是使用者資料，其次是郵件內容，再其次是衍生內容；沒有被任何來源參照的檔案
/// （本次執行中寫入、尚未參照，或等待下次啟動清理的）另列一類，所以四個類別相加等於內容檔案區的實際大小。
/// </summary>
/// <param name="DatabaseBytes">郵件資料庫的檔案大小，含預寫日誌（WAL）與共用記憶體檔。</param>
/// <param name="SearchIndexBytes">
/// 其中全文索引（主要與變體索引、每封郵件的索引狀態）佔用的大小：資料庫提供頁面統計時以資料表的頁數計算，
/// 否則以索引資料表中儲存的位元組估計（不含頁面的額外空間，略小於實際）。兩者都無法取得時為 <see langword="null"/>，
/// 這時全文索引只包含在資料庫的大小中。
/// </param>
/// <param name="AiResultCacheBytes">其中 AI 結果快取佔用的大小（結果的文字），以位元組估計。</param>
/// <param name="DownloadedMail">可重新下載的郵件內文與附件（被郵件的 MIME 部分或完整原始內容參照）。</param>
/// <param name="DerivedContent">衍生內容（台灣繁體顯示的轉換結果）。</param>
/// <param name="UserData">使用者資料：被草稿、待寄、本機封存、簽名與範本等不可回收的來源參照；只顯示，不可清除。</param>
/// <param name="Unreferenced">沒有被任何來源參照的檔案；下次啟動時的清理會刪除建立於那次啟動之前的。</param>
public sealed record StorageUsage(
    long DatabaseBytes,
    long? SearchIndexBytes,
    long AiResultCacheBytes,
    ContentUsage DownloadedMail,
    ContentUsage DerivedContent,
    ContentUsage UserData,
    ContentUsage Unreferenced)
{
    /// <summary>內容檔案區的合計。</summary>
    public ContentUsage ContentTotal => new(
        DownloadedMail.Files + DerivedContent.Files + UserData.Files + Unreferenced.Files,
        DownloadedMail.Bytes + DerivedContent.Bytes + UserData.Bytes + Unreferenced.Bytes);
}

/// <summary>可以清除的快取。</summary>
public enum CacheKind
{
    /// <summary>衍生內容：台灣繁體顯示的轉換結果；之後開信時重新轉換。</summary>
    DerivedContent,

    /// <summary>AI 結果快取；之後需要時重新執行 AI。</summary>
    AiResults,

    /// <summary>
    /// 已下載的郵件內容：可回收的郵件內文、附件與完整原始內容標回未下載，之後開信時重新下載。
    /// 草稿與本機封存的郵件不受影響。
    /// </summary>
    DownloadedMail,
}

/// <summary>一次清除的結果。</summary>
/// <param name="RemovedEntries">移除的項目數：衍生內容的筆數、AI 結果的筆數，或標回未下載的郵件數。</param>
/// <param name="DeletedFiles">刪除的內容檔案數。</param>
/// <param name="FreedBytes">刪除的內容檔案合計的位元組數。</param>
/// <remarks>
/// 不再被參照、但本次執行中才寫入的檔案（參照可能還沒提交）與正被讀取的檔案這次不刪除，
/// 它們在用量中歸入沒有被參照的類別，下次啟動時的清理刪除它們。
/// </remarks>
public sealed record CacheClearResult(int RemovedEntries, int DeletedFiles, long FreedBytes);

/// <summary>
/// 「資料與維護」的用量與快取清除。清除只刪除可回收的來源參照的檔案：被草稿、待寄、本機封存等不可回收的來源參照的檔案永遠不被刪除；
/// 正被讀取的檔案刪除失敗時留到下次啟動時的清理。所有方法都可以從任何執行緒呼叫，在背景執行，不連線。
/// </summary>
public interface IStorageMaintenance
{
    /// <summary>計算目前的用量：讀取資料庫的統計並列舉內容檔案區。</summary>
    /// <param name="cancellationToken">取消時以 <see cref="OperationCanceledException"/> 結束。</param>
    Task<StorageUsage> MeasureAsync(CancellationToken cancellationToken);

    /// <summary>清除一種快取，分批進行，每批一個背景優先級的交易。</summary>
    /// <param name="kind">要清除的快取。</param>
    /// <param name="cancellationToken">在批次之間取消；已提交的批次不復原。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> 不是定義的值。</exception>
    Task<CacheClearResult> ClearAsync(CacheKind kind, CancellationToken cancellationToken);
}

/// <summary>全文索引重建的狀態。</summary>
public enum SearchIndexRebuildState
{
    /// <summary>沒有在重建，也不需要重建。</summary>
    Idle,

    /// <summary>重建中。</summary>
    Rebuilding,

    /// <summary>
    /// 上一次重建被取消或失敗，索引只有一部分：還沒重寫的郵件搜尋不到。再重建一次，或重新啟動 MailDesk
    /// （啟動後的背景補上會重寫它們）。需要處理中心以它顯示一個項目。
    /// </summary>
    NeedsRebuild,
}

/// <summary>全文索引重建的狀態與進度。</summary>
/// <param name="State">狀態。</param>
/// <param name="Processed">重建中與上一次重建結束時已重寫的郵件數。</param>
/// <param name="Total">重建開始時的郵件數；只供估計進度，重建期間新增的郵件可能讓已重寫數超過它。</param>
public readonly record struct SearchIndexRebuildStatus(SearchIndexRebuildState State, int Processed, int Total);

/// <summary>
/// 在背景完整重建全文索引（清空之後由新到舊逐批重寫），顯示進度、可以取消。整個應用程式一個，同時最多一次重建。
/// 重建期間搜尋照常可以使用，但還沒重寫的郵件暫時搜尋不到；內文已被回收的郵件重建後只有標頭的欄位。
/// 狀態只保存在記憶體：重新啟動後，還沒重寫的郵件由啟動後的背景補上完成，所以狀態回到 <see cref="SearchIndexRebuildState.Idle"/>。
/// </summary>
/// <remarks>所有成員都可以從任何執行緒呼叫；<see cref="Changed"/> 在任意執行緒上引發，介面自行轉到介面執行緒。</remarks>
public interface ISearchIndexRebuild
{
    /// <summary>目前的狀態與進度。</summary>
    SearchIndexRebuildStatus Status { get; }

    /// <summary><see cref="Status"/> 改變之後引發：開始、每一批提交之後與結束時。</summary>
    event EventHandler? Changed;

    /// <summary>目前或最近一次重建的工作；它不會以例外結束（取消與失敗都反映在 <see cref="Status"/>）。</summary>
    Task Completion { get; }

    /// <summary>在背景開始重建。已經在重建時不做任何事並傳回 <see langword="false"/>。</summary>
    bool Start();

    /// <summary>取消進行中的重建；狀態成為 <see cref="SearchIndexRebuildState.NeedsRebuild"/>。沒有在重建時不做任何事。</summary>
    void Cancel();
}
