using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Mime.Composing;

/// <summary>組裝好的郵件。</summary>
/// <param name="Bytes">
/// 規範形式的 MIME 位元組：CRLF 換行、以換行結尾、全部是 7 位元 ASCII、每行不超過 998 位元組，
/// 而且以 MimeKit 解析後重新序列化逐位元組相同。寄送與附加時各自以 <c>MimeMessage.Load</c> 從這份位元組解析，不修改它。
/// </param>
/// <param name="MessageId">Message-ID（含角括號）。</param>
/// <param name="Envelope">寄送的快照的信封；草稿副本為 <see langword="null"/>。</param>
public sealed record AssembledMessage(byte[] Bytes, string MessageId, SubmissionEnvelope? Envelope);

/// <summary>已寫入內容檔案區的郵件。</summary>
/// <param name="Content">位元組在內容檔案區的位址。</param>
/// <param name="Size">位元組數。</param>
/// <param name="MessageId">Message-ID（含角括號）。</param>
/// <param name="Envelope">寄送的快照的信封；草稿副本為 <see langword="null"/>。</param>
public sealed record StoredAssembledMessage(ContentHash Content, long Size, string MessageId, SubmissionEnvelope? Envelope);

/// <summary>組裝失敗的原因。</summary>
public enum MessageAssemblyFailure
{
    /// <summary>附件的內容不在內容檔案區（附件需要重新加入）。</summary>
    AttachmentContentMissing,

    /// <summary>組裝的結果不是規範形式；這表示組裝的程式有缺陷，不是使用者的資料造成的。</summary>
    NotCanonical,
}

/// <summary>組裝無法完成。訊息不含位址、主旨或內文。</summary>
public sealed class MessageAssemblyException : Exception
{
    public MessageAssemblyException()
    {
    }

    public MessageAssemblyException(string message)
        : base(message)
    {
    }

    public MessageAssemblyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public MessageAssemblyException(MessageAssemblyFailure reason, string message)
        : base(message)
    {
        Reason = reason;
    }

    /// <summary>原因。</summary>
    public MessageAssemblyFailure Reason { get; }
}

/// <summary>
/// 把草稿保存的結果組裝成規範形式的 MIME 位元組：寄送的快照（凍結時）與上傳到伺服器草稿資料夾的副本使用同一個組裝。
/// </summary>
/// <remarks>
/// 結構：<c>multipart/mixed</c>（有附件時）包住 <c>multipart/alternative</c>（<c>text/plain</c> 與 <c>text/html</c>，
/// 有被參照的內嵌圖片時 <c>text/html</c> 換成包住它與圖片的 <c>multipart/related</c>）；純文字格式只有 <c>text/plain</c>。
/// 附件中帶 <c>method</c> 參數的 <c>text/calendar</c>（會議邀請的 iTIP 回覆）不是附件，而是 <c>multipart/alternative</c> 的最後一個版本
/// （純文字格式因此也成為 <c>text/plain</c> 與它的 <c>multipart/alternative</c>）。
/// 沒有的層省略。標頭依序是 From、Reply-To、To、Cc、Bcc（只有草稿副本）、Subject、Date、Message-ID、In-Reply-To、References、
/// X-MailDesk-Draft-Revision（只有草稿副本）、MIME-Version；沒有 User-Agent、X-Mailer 或任何揭露電腦名稱的標頭。
/// 文字部分是 UTF-8 的 quoted-printable，附件與內嵌圖片是 base64，非 ASCII 的標頭是 RFC 2047 的 UTF-8。
/// </remarks>
public interface IMessageAssembler
{
    /// <summary>
    /// 組裝並驗證規範形式。同步執行（只讀取附件內容），所以可以在寫入交易之中呼叫。
    /// </summary>
    /// <param name="message">輸入；附件都必須有內容。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ArgumentException">輸入不合法：Message-ID 是空的、寄送的快照沒有任何收件者、草稿副本的修訂不大於 0。</exception>
    /// <exception cref="MessageAssemblyException">附件的內容不在內容檔案區，或結果不是規範形式。</exception>
    AssembledMessage Assemble(MessageAssembly message, CancellationToken cancellationToken = default);

    /// <summary>
    /// 組裝後把位元組寫入內容檔案區（凍結的第一步）。寫入之後的失敗會留下沒有參照的內容檔案，由內容檔案區的清理回收。
    /// </summary>
    /// <exception cref="ArgumentException">同 <see cref="Assemble"/>。</exception>
    /// <exception cref="MessageAssemblyException">同 <see cref="Assemble"/>。</exception>
    /// <exception cref="IOException">無法寫入內容檔案區。</exception>
    Task<StoredAssembledMessage> AssembleToStoreAsync(MessageAssembly message, CancellationToken cancellationToken = default);
}
