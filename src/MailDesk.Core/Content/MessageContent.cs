using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Content;

/// <summary>一次內容請求的結果。</summary>
public enum ContentOutcome
{
    /// <summary>內容已在本機（原本就有，或這次下載完成）。</summary>
    Completed,

    /// <summary>需要連線：無法連到伺服器（離線、連線中斷或逾時）。連線恢復後可以再請求。</summary>
    NeedsConnection,

    /// <summary>帳號沒有在同步（停用、移除或尚未啟動），這次不下載。</summary>
    AccountNotSyncing,

    /// <summary>
    /// 帳號層級的問題，不是這封郵件的問題：下載連線的驗證被拒、供應者或組織不允許，或伺服器暫時無法服務、拒絕更多連線。
    /// 帳號的同步狀態說明原因；使用者處理之後再請求。
    /// </summary>
    AccountError,

    /// <summary>伺服器上已經沒有可以下載的副本（資料夾或郵件已不存在、世代改變）；等下一輪同步之後再試。</summary>
    NotOnServer,

    /// <summary>本機沒有這封郵件或這個部分。</summary>
    NotFound,

    /// <summary>其他失敗（伺服器或協定的錯誤、寫入失敗）；可以再請求。</summary>
    Failed,
}

/// <summary>MIME 部分的種類，與同步依結構判定的角色相同。</summary>
public enum ContentPartKind
{
    /// <summary>要顯示的文字部分。</summary>
    Body,

    /// <summary>被內文參照的資源，例如內嵌的圖片。</summary>
    Inline,

    /// <summary>附件。</summary>
    Attachment,

    /// <summary>其他，例如簽章。</summary>
    Other,
}

/// <summary>下載的進度。</summary>
/// <param name="BytesReceived">已從伺服器收到的位元組數（傳輸編碼解除之前）。</param>
/// <param name="EstimatedTotal">估計的總位元組數；無法估計時為 <see langword="null"/>。只供顯示，實際可能略多或略少。</param>
public readonly record struct ContentDownloadProgress(long BytesReceived, long? EstimatedTotal);

/// <summary>一個尚未下載到本機的 MIME 部分。</summary>
/// <param name="Section">部分編號，例如 <c>2</c>、<c>1.2</c>。</param>
/// <param name="Kind">種類。</param>
/// <param name="ContentType">內容類型。</param>
/// <param name="FileName">檔名；沒有時為 <see langword="null"/>。</param>
/// <param name="Size">解碼後大小的估計（位元組）；伺服器沒有提供時為 <see langword="null"/>。</param>
public sealed record MissingPart(string Section, ContentPartKind Kind, string ContentType, string? FileName, long? Size);

/// <summary>開啟討論串時請求郵件的內文與內嵌部分。</summary>
/// <param name="Messages">討論串中要顯示的郵件。</param>
/// <param name="Displayed">目前被顯示的郵件；它最先處理。不在 <paramref name="Messages"/> 中時一併處理。</param>
public sealed record BodyRequest(IReadOnlyList<MessageId> Messages, MessageId? Displayed = null);

/// <summary>一封郵件的內容請求的結果。</summary>
/// <param name="Message">郵件。</param>
/// <param name="Outcome">結果。</param>
public readonly record struct MessageContentResult(MessageId Message, ContentOutcome Outcome);

/// <summary>匯出原始郵件的結果。</summary>
/// <param name="Outcome">結果；<see cref="ContentOutcome.Completed"/> 時完整原始內容已寫入目的串流。</param>
/// <param name="MissingParts">
/// 沒有完成時，尚未下載到本機的部分與它們的大小（例如離線時告訴使用者還缺哪些內容）；完成時是空的。
/// </param>
public sealed record RawExportResult(ContentOutcome Outcome, IReadOnlyList<MissingPart> MissingParts);

/// <summary>
/// 郵件內容的按需下載：閱讀畫面開啟討論串時的內文與內嵌部分、使用者開啟或儲存的部分（附件），以及匯出原始郵件。
/// 所有請求都以互動優先級在帳號的下載連線上處理，優先於背景的預抓；所有方法都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// 下載的內容寫入本機後，郵件的下載完整性、摘要與全文索引在同一個交易中更新，所以之後讀取討論串內容
/// （<see cref="IThreadReader"/>）就看得到它。下載只讀取伺服器，不改變伺服器上的郵件（例如不會因此成為已讀）。
/// </remarks>
public interface IMessageContentService
{
    /// <summary>
    /// 下載郵件中尚未在本機的內文與內嵌部分（不限大小）。被顯示的郵件最先，其餘依清單的順序；每封郵件各自完成，
    /// 一封郵件的問題不影響其他郵件。帳號層級的結果（需要連線、帳號沒有在同步、<see cref="ContentOutcome.AccountError"/>）
    /// 例外：其餘郵件不再嘗試，以同一個結果回報。附件不在這裡下載。
    /// </summary>
    /// <param name="request">要顯示的郵件。</param>
    /// <param name="cancellationToken">取消尚未完成的下載；已完成的保留。</param>
    /// <returns>每封郵件的結果，依處理的順序（被顯示的郵件在最前面）。</returns>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// 把一個 MIME 部分（通常是附件）解碼後的內容寫入 <paramref name="destination"/>；尚未在本機時先下載。
    /// 大的部分以 1 MB 的區段下載，不整個放在記憶體中。
    /// </summary>
    /// <param name="message">郵件。</param>
    /// <param name="section">部分編號。</param>
    /// <param name="destination">寫入的串流；只有結果是 <see cref="ContentOutcome.Completed"/> 時才寫入，取消時可能只寫了一部分。</param>
    /// <param name="progress">下載的進度；內容已在本機時不回報。</param>
    /// <param name="cancellationToken">取消；下載中取消時不留下任何暫存檔。</param>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    Task<ContentOutcome> DownloadPartAsync(MessageId message, string section, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 匯出原始郵件（EML）：把完整原始內容寫入 <paramref name="destination"/>；尚未在本機時先下載，
    /// 下載後郵件的下載完整性成為完整原始內容。無法下載時（例如離線）回報原因與尚未下載的部分。
    /// </summary>
    /// <param name="message">郵件。</param>
    /// <param name="destination">寫入的串流；只有完成時才寫入，取消時可能只寫了一部分。</param>
    /// <param name="progress">下載的進度；內容已在本機時不回報。</param>
    /// <param name="cancellationToken">取消；下載中取消時不留下任何暫存檔。</param>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    Task<RawExportResult> ExportRawAsync(MessageId message, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default);
}
