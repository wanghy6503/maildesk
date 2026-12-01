namespace MailDesk.Core.Mailbox;

/// <summary>一封郵件的內文是否已在本機。</summary>
public enum BodyAvailability
{
    /// <summary>只下載了標頭。</summary>
    HeadersOnly,

    /// <summary>內文已可顯示。</summary>
    Available,
}

/// <summary>附件的中繼資料；內容另外下載。</summary>
/// <param name="FileName">檔名。</param>
/// <param name="Size">位元組數。</param>
/// <param name="ContentType">MIME 類型。</param>
public sealed record AttachmentInfo(string FileName, long Size, string ContentType);

/// <summary>討論串中的一封郵件。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="From">寄件者。</param>
/// <param name="To">收件者。</param>
/// <param name="Cc">副本收件者。</param>
/// <param name="Date">郵件的時間。</param>
/// <param name="IsUnread">未讀。</param>
/// <param name="IsDraft">尚未寄出的草稿。</param>
/// <param name="Attachments">附件。</param>
/// <param name="Body">內文是否已可顯示。</param>
public sealed record ThreadMessage(
    MessageId Id,
    EmailAddress From,
    IReadOnlyList<EmailAddress> To,
    IReadOnlyList<EmailAddress> Cc,
    DateTimeOffset Date,
    bool IsUnread,
    bool IsDraft,
    IReadOnlyList<AttachmentInfo> Attachments,
    BodyAvailability Body);

/// <summary>一個討論串的內容。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="Subject">主旨；沒有主旨時是空字串。</param>
/// <param name="Messages">郵件，依時間由舊到新排列。</param>
public sealed record ThreadContent(ThreadId Id, AccountId Account, string Subject, IReadOnlyList<ThreadMessage> Messages);

/// <summary>內文的格式。</summary>
public enum MessageBodyFormat
{
    PlainText,
    Html,
}

/// <summary>一封郵件可顯示的內文。</summary>
/// <param name="Message">郵件的識別碼。</param>
/// <param name="Content">內文。</param>
/// <param name="Format">格式。</param>
public sealed record MessageBody(MessageId Message, string Content, MessageBodyFormat Format);

/// <summary>討論串內容與郵件內文的讀取介面。</summary>
public interface IThreadReader
{
    /// <summary>取得討論串的郵件清單；討論串不存在時為 <see langword="null"/>。</summary>
    ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken);

    /// <summary>取得一封郵件可顯示的內文；郵件不存在或內文尚未下載時為 <see langword="null"/>。</summary>
    ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken);
}
