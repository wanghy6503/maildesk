using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>
/// 回覆、轉寄與再次寄送的來源郵件：推導只使用這裡的標頭與部分清單，不讀資料庫。
/// </summary>
/// <param name="Message">郵件的識別碼。</param>
/// <param name="Thread">所屬的討論串。</param>
/// <param name="Account">所屬帳號；回覆與轉寄的草稿固定屬於它。</param>
/// <param name="MessageIdHeader">Message-ID 標頭（含角括號）；沒有時為 <see langword="null"/>。</param>
/// <param name="References">References 標頭的識別（各含角括號），依標頭中的順序。</param>
/// <param name="From">寄件者；標頭缺少時為 <see langword="null"/>。</param>
/// <param name="To">收件者。</param>
/// <param name="Cc">副本。</param>
/// <param name="ReplyTo">回覆地址；沒有時是空的。</param>
/// <param name="Subject">主旨；沒有時是空字串。</param>
/// <param name="Date">Date 標頭；標頭缺少時由呼叫端改用收信時間。</param>
public sealed record SourceMessage(
    MessageId Message,
    ThreadId Thread,
    AccountId Account,
    string? MessageIdHeader,
    IReadOnlyList<string> References,
    EmailAddress? From,
    IReadOnlyList<EmailAddress> To,
    IReadOnlyList<EmailAddress> Cc,
    IReadOnlyList<EmailAddress> ReplyTo,
    string Subject,
    DateTimeOffset Date)
{
    /// <summary>一般附件（轉寄與再次寄送時全部複製）。</summary>
    public IReadOnlyList<SourcePart> Attachments { get; init; } = [];

    /// <summary>內嵌資源（有 Content-ID、可能被內文以 <c>cid:</c> 參照；只複製被引文參照的）。</summary>
    public IReadOnlyList<SourcePart> InlineParts { get; init; } = [];
}

/// <summary>來源郵件的一個 MIME 部分。</summary>
/// <param name="Section">MIME 部分編號，複製時以它指定部分。</param>
/// <param name="FileName">檔名；沒有時是空字串。</param>
/// <param name="ContentType">MIME 類型。</param>
/// <param name="Size">位元組數；未知時為 <see langword="null"/>。</param>
/// <param name="ContentId">Content-ID（可能帶角括號）；沒有時為 <see langword="null"/>。</param>
public sealed record SourcePart(string Section, string FileName, string ContentType, long? Size, string? ContentId);
