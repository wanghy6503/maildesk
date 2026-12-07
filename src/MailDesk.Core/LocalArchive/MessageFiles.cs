using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;

namespace MailDesk.Core.LocalArchive;

/// <summary>無法開啟一個郵件檔的原因。</summary>
public enum MessageFileProblem
{
    /// <summary>檔案不存在。</summary>
    NotFound,

    /// <summary>檔案超過大小上限（50 MB）。</summary>
    TooLarge,

    /// <summary>內容不是郵件（MIME 解析不出任何標頭）。</summary>
    NotMail,

    /// <summary>檔案無法讀取（沒有權限、被其他程式鎖定等）。</summary>
    Unreadable,
}

/// <summary>
/// 從檔案讀入的一封郵件：只在記憶體中，沒有寫入郵件資料庫。識別碼是負數，不會與資料庫中的郵件、討論串或帳號相同；
/// 所有部分的內容都已在記憶體中（不需要下載）。
/// </summary>
public sealed class MessageFile
{
    /// <summary>檔名（不含路徑）；視窗標題與匯入時的說明用。</summary>
    public required string Name { get; init; }

    /// <summary>檔案的完整原始內容（讀入後檔案已經關閉）。</summary>
    public required ReadOnlyMemory<byte> Raw { get; init; }

    /// <summary>只有這一封郵件的討論串；附件的內容都已在本機。</summary>
    public required ThreadContent Thread { get; init; }

    /// <summary>依結構順序、已解碼的內文部分。</summary>
    public required IReadOnlyList<BodyText> Bodies { get; init; }

    /// <summary>內嵌部分（都已在本機）。</summary>
    public required IReadOnlyList<InlinePartInfo> InlineParts { get; init; }

    /// <summary>解除傳輸編碼後的部分內容，以部分編號為鍵。</summary>
    public required IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Parts { get; init; }

    /// <summary>郵件。</summary>
    public MessageId Message => Thread.Messages[0].Id;
}

/// <summary>開啟郵件檔的結果：郵件或原因，恰好一個。</summary>
/// <param name="File">郵件；無法開啟時為 <see langword="null"/>。</param>
/// <param name="Problem">無法開啟的原因；開啟成功時為 <see langword="null"/>。</param>
public sealed record MessageFileResult(MessageFile? File, MessageFileProblem? Problem);

/// <summary>一個郵件檔的內容管線：框架文件與複製用的文字，規則與閱讀區相同，內嵌圖片取自檔案本身。</summary>
/// <param name="Renderer">產生框架文件。</param>
/// <param name="Text">取得內文文字。</param>
public sealed record MessageFileRendering(IMessageRenderer Renderer, IMessageTextSource Text);

/// <summary>
/// 電腦上的郵件檔（<c>.eml</c>）：讀入（上限 50 MB，讀完立即關閉檔案）、以與同步相同的 MIME 解析建立暫時的郵件模型，
/// 並提供與閱讀區相同的內容管線（消毒、資源政策、<c>cid:</c> 圖片、繁體顯示）。不寫入郵件資料庫，也不連線。
/// 所有方法都可以從任何執行緒呼叫。
/// </summary>
public interface IMessageFiles
{
    /// <summary>讀入並解析一個檔案；不存在、太大、不是郵件或無法讀取時以結果說明，不擲出例外（取消除外）。</summary>
    /// <param name="path">檔案的絕對路徑。</param>
    /// <param name="cancellationToken">取消。</param>
    Task<MessageFileResult> OpenAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>這個檔案的內容管線。遠端內容只在使用者放行時、經由與閱讀區相同的代取取得。</summary>
    MessageFileRendering RenderingFor(MessageFile file);
}
