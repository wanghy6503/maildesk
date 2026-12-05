using MailDesk.Core.Compose;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Mime.Composing;

/// <summary>組裝的用途：決定密件副本與草稿修訂兩個標頭。</summary>
public enum MessageAssemblyPurpose
{
    /// <summary>寄送的快照：沒有 Bcc 標頭（密件副本只在信封中），也沒有草稿修訂的標頭；結果帶有信封。</summary>
    Submission,

    /// <summary>
    /// 上傳到伺服器草稿資料夾的副本：保留 Bcc 標頭，另加 <c>X-MailDesk-Draft-Revision</c>（只存在伺服器上的草稿副本，
    /// 寄出的郵件沒有）；結果沒有信封。
    /// </summary>
    DraftCopy,
}

/// <summary>寄件者：寄件身分的顯示名稱、位址與選用的回覆地址。</summary>
/// <param name="DisplayName">顯示名稱；沒有時是空字串（From 只有位址）。</param>
/// <param name="Address">位址；也是信封的 MAIL FROM。</param>
/// <param name="ReplyTo">回覆地址；有值時加上 Reply-To 標頭，沒有時為 <see langword="null"/>。</param>
public sealed record MessageSender(string DisplayName, string Address, string? ReplyTo = null);

/// <summary>
/// 一個附件或內嵌圖片的內容來源：內容檔案區中的雜湊，或由呼叫端提供、每次組裝開啟一次的資料流。
/// 組裝只讀取內容，不修改也不保留它。
/// </summary>
public sealed class AttachmentContent
{
    private AttachmentContent(ContentHash? hash, Func<Stream>? open)
    {
        Hash = hash;
        Open = open;
    }

    /// <summary>內容檔案區中的內容；以 <see cref="FromStore"/> 建立時有值。</summary>
    public ContentHash? Hash { get; }

    /// <summary>開啟內容的方法；以 <see cref="FromStream"/> 建立時有值。</summary>
    public Func<Stream>? Open { get; }

    /// <summary>內容在內容檔案區；組裝時找不到這個雜湊的檔案會擲出 <see cref="MessageAssemblyException"/>。</summary>
    public static AttachmentContent FromStore(ContentHash hash) => new(hash, null);

    /// <summary>
    /// 內容由 <paramref name="open"/> 開啟：每次組裝呼叫一次，傳回的資料流由組裝讀完後釋放。
    /// 測試與不經過內容檔案區的呼叫端使用。
    /// </summary>
    public static AttachmentContent FromStream(Func<Stream> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        return new AttachmentContent(null, open);
    }

    /// <summary>內容是固定的位元組。</summary>
    public static AttachmentContent FromBytes(ReadOnlyMemory<byte> bytes) => FromStream(() => new MemoryStream(bytes.ToArray(), writable: false));
}

/// <summary>
/// 一個要放進郵件的附件或內嵌圖片。內容一律以 base64 傳輸（包含 <c>message/rfc822</c> 與文字類型的附件），
/// 所以收件端解碼後的位元組與內容來源完全相同。
/// </summary>
/// <param name="FileName">檔名；<c>Content-Disposition</c> 的 <c>filename</c> 以 RFC 2231、<c>Content-Type</c> 的 <c>name</c> 以 RFC 2047 編碼。</param>
/// <param name="ContentType">MIME 類型（例如 <c>image/png</c>、<c>message/rfc822</c>）；無法解析時以 <c>application/octet-stream</c> 寄出。</param>
/// <param name="Content">內容來源。</param>
public sealed record AssemblyAttachment(string FileName, string ContentType, AttachmentContent Content)
{
    /// <summary>
    /// 內嵌圖片的 Content-ID（可以帶角括號）；一般附件為 <see langword="null"/>。內嵌圖片只在 HTML 格式、
    /// 而且 HTML 以 <c>cid:</c> 參照它（不分大小寫）時放進 <c>multipart/related</c>，其他的不寄出。
    /// </summary>
    public string? ContentId { get; init; }
}

/// <summary>
/// 組裝一封郵件需要的全部資料：草稿保存的結果加上凍結的時間。同樣的輸入（加上同樣的亂數來源）產生同樣的位元組。
/// </summary>
public sealed record MessageAssembly
{
    /// <summary>用途。</summary>
    public required MessageAssemblyPurpose Purpose { get; init; }

    /// <summary>寄件者。</summary>
    public required MessageSender From { get; init; }

    /// <summary>收件者、副本與密件副本，依草稿中的順序。寄送的快照至少要有一個位址。</summary>
    public required DraftAddresses Recipients { get; init; }

    /// <summary>主旨；可以是空字串。</summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>Message-ID（含或不含角括號都可以），不得為空；不會自動產生。</summary>
    public required string MessageId { get; init; }

    /// <summary>In-Reply-To 的 Message-ID（含或不含角括號）；沒有時為 <see langword="null"/>。</summary>
    public string? InReplyTo { get; init; }

    /// <summary>References 的 Message-ID，依原本的順序（含或不含角括號）。</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>Date 標頭：凍結的時間，連同它的時區位移原樣寫出。</summary>
    public required DateTimeOffset Date { get; init; }

    /// <summary>內文格式：HTML 是 <c>text/plain</c> 與 <c>text/html</c> 的 <c>multipart/alternative</c>，純文字只有 <c>text/plain</c>。</summary>
    public required DraftFormat Format { get; init; }

    /// <summary>編輯器序列化的 HTML；純文字格式不使用。</summary>
    public string Html { get; init; } = string.Empty;

    /// <summary>編輯器序列化的純文字；換行可以是 LF、CRLF 或 CR，寄出時一律是 CRLF。</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>附件與內嵌圖片，依草稿中的順序；附件依這個順序放進 <c>multipart/mixed</c>。</summary>
    public IReadOnlyList<AssemblyAttachment> Attachments { get; init; } = [];

    /// <summary>草稿副本的修訂（<see cref="MessageAssemblyPurpose.DraftCopy"/> 時必須大於 0）；寄送的快照不使用。</summary>
    public long DraftRevision { get; init; }
}
