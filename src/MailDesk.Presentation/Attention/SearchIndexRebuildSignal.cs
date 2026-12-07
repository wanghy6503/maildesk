using MailDesk.Core.Maintenance;

namespace MailDesk.Presentation.Attention;

/// <summary>
/// 把全文索引重建的狀態轉成需要處理中心讀取的訊號：上一次重建被取消或失敗、索引只有一部分時需要重建。
/// 重建開始、每一批提交與結束時都轉送變更；中心自己比較前後的值。
/// </summary>
public sealed class SearchIndexRebuildSignal : ISearchIndexRebuildSignal
{
    private readonly ISearchIndexRebuild _rebuild;

    /// <param name="rebuild">全文索引的重建；整個應用程式一個。</param>
    public SearchIndexRebuildSignal(ISearchIndexRebuild rebuild)
    {
        ArgumentNullException.ThrowIfNull(rebuild);
        _rebuild = rebuild;
    }

    /// <inheritdoc />
    public bool NeedsRebuild => _rebuild.Status.State == SearchIndexRebuildState.NeedsRebuild;

    /// <inheritdoc />
    public event EventHandler? Changed
    {
        add => _rebuild.Changed += value;
        remove => _rebuild.Changed -= value;
    }
}
