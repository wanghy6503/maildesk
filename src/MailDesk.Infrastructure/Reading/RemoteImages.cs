using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Reading;

/// <summary>主機代取遠端圖片的結果。</summary>
public enum RemoteImageOutcome
{
    /// <summary>取得，而且內容是允許的圖片格式。</summary>
    Fetched,

    /// <summary>依政策拒絕：不允許的協定或位址（含轉址之後）、不是允許的圖片格式、超過大小上限。</summary>
    Refused,

    /// <summary>連線或伺服器的錯誤。</summary>
    Failed,

    /// <summary>逾時。</summary>
    TimedOut,
}

/// <summary>一張取得的遠端圖片。</summary>
/// <param name="Bytes">圖片的位元組。</param>
/// <param name="MediaType">依內容的開頭判斷的格式：<c>image/png</c>、<c>image/jpeg</c>、<c>image/gif</c> 或 <c>image/webp</c>。</param>
public sealed record RemoteImage(ReadOnlyMemory<byte> Bytes, string MediaType);

/// <summary>代取的結果。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="Image">取得時的圖片；其他結果為 <see langword="null"/>。</param>
public sealed record RemoteImageResult(RemoteImageOutcome Outcome, RemoteImage? Image = null);

/// <summary>
/// 使用者放行遠端內容之後，由主機代替閱讀區的瀏覽器取得遠端圖片（瀏覽器沒有對外網路）。
/// 不帶 Cookie、認證與來源資訊；拒絕迴路、私有、鏈路本機、CGNAT、多播與未指定位址（名稱解析之後、每次轉址都檢查）；
/// 只接受 PNG、JPEG、GIF、WebP；單張的大小與逾時有上限；同一封郵件的同一個網址在這次執行只取得一次。
/// 呼叫端負責「只有放行而且不在垃圾郵件中的郵件才呼叫」。
/// </summary>
public interface IRemoteImageFetcher
{
    /// <summary>取得一張遠端圖片；不擲出例外（取消除外）。</summary>
    /// <param name="message">要顯示這張圖片的郵件；快取以郵件與網址為鍵。</param>
    /// <param name="url">圖片的網址；只接受 <c>http</c> 與 <c>https</c>。</param>
    /// <param name="cancellationToken">取消。</param>
    Task<RemoteImageResult> FetchAsync(MessageId message, Uri url, CancellationToken cancellationToken = default);
}
