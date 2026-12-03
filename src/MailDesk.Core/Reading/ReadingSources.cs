using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Reading;

/// <summary>讀取一封郵件的內文時的結果。</summary>
public enum BodyReadState
{
    /// <summary>內文部分都已下載（郵件沒有任何內文部分時也是這個結果，<see cref="BodyReadResult.Bodies"/> 是空的）。</summary>
    Available,

    /// <summary>至少一個內文部分尚未下載；應以下載服務請求。</summary>
    NotDownloaded,

    /// <summary>
    /// 資料庫參照的內容檔案不存在。讀取來源已修正參照（視為尚未下載），呼叫端應重新請求下載一次。
    /// </summary>
    Missing,

    /// <summary>郵件不存在，或已沒有任何副本。</summary>
    NotFound,
}

/// <summary>一封郵件的內文與內嵌部分。</summary>
/// <param name="State">結果。</param>
/// <param name="Bodies">依結構順序、已解碼的內文部分；只有 <see cref="BodyReadState.Available"/> 時有內容。</param>
/// <param name="InlineParts">郵件所有的內嵌部分（不論是否已下載）；郵件存在時都有內容。</param>
public sealed record BodyReadResult(BodyReadState State, IReadOnlyList<BodyText> Bodies, IReadOnlyList<InlinePartInfo> InlineParts);

/// <summary>閱讀需要的內文來源：區分已下載、尚未下載、內容遺失與郵件不存在。</summary>
public interface IMessageBodySource
{
    /// <summary>讀取一封郵件的內文部分（依字元集解碼）與內嵌部分的清單。不擲出例外（取消除外）。</summary>
    ValueTask<BodyReadResult> ReadBodiesAsync(MessageId message, CancellationToken cancellationToken = default);
}

/// <summary>閱讀區顯示的討論串的變化通知。</summary>
public interface IThreadContentWatcher
{
    /// <summary>
    /// 討論串的郵件新增或移除、郵件的內文或內嵌部分下載完成、旗標改變時呼叫 <paramref name="changed"/>。
    /// 通知可能在任何執行緒上、可能合併多次變化，收到後重新讀取討論串；釋放傳回的物件後不再通知。
    /// </summary>
    IDisposable Watch(ThreadId thread, Action changed);
}
