namespace MailDesk.Core.Search;

/// <summary>
/// 全文索引補上的進度快照。索引的規則改變（索引版本加一）或資料庫移轉之後，沒有以目前規則索引的郵件由背景逐批補上；
/// 補上期間搜尋照常進行，但這些郵件可能還找不到。
/// </summary>
/// <param name="Pending">
/// 尚未以目前規則索引的郵件數。補上開始與每一輪結束時精確計算，期間每批減去寫入的數量，所以是估計值；
/// 不會小於 0。
/// </param>
/// <param name="Total">
/// 郵件總數，與 <paramref name="Pending"/> 同時計算；補上期間新增的郵件由增量維護直接以目前規則索引，不計入，
/// 所以只供估計進度（已完成的比例是 <c>(Total - Pending) / Total</c>）。
/// </param>
/// <param name="IsBackfilling">
/// 正在補上。為假時：<paramref name="Pending"/> 為 0 表示全部郵件都以目前規則索引；大於 0 表示補上被取消或失敗，
/// 剩下的郵件在下次啟動時繼續補上。
/// </param>
public readonly record struct SearchIndexProgress(int Pending, int Total, bool IsBackfilling);

/// <summary>
/// 全文索引補上的進度，供搜尋的涵蓋範圍顯示「索引更新中」與進度。應用程式啟動後自動開始補上。
/// 有簡繁通用時，進度另外包含變體的重寫（功能開啟、字典或保護詞改變之後），兩者的剩下數相加。
/// </summary>
public interface ISearchIndexStatus
{
    /// <summary>
    /// 目前的進度，可以在任何執行緒上讀取。啟動後第一次計算完成之前是 <c>default</c>
    /// （<see cref="SearchIndexProgress.Pending"/> 與 <see cref="SearchIndexProgress.Total"/> 為 0、沒有在補上）。
    /// </summary>
    SearchIndexProgress Current { get; }

    /// <summary>
    /// <see cref="Current"/> 改變時引發：第一次計算之後、補上的每一批提交之後與補上結束時，每一批最多一次。
    /// 可能在任何執行緒上引發；處理常式不得長時間佔用執行緒，介面自行轉到介面執行緒。
    /// </summary>
    event EventHandler? Changed;
}
