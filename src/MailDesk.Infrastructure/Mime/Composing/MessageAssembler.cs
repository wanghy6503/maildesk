using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Content;
using MimeKit;

namespace MailDesk.Infrastructure.Mime.Composing;

/// <summary><see cref="IMessageAssembler"/> 的實作，以 MimeKit 建立結構，以 <see cref="CanonicalMime"/> 驗證結果。</summary>
public sealed class MessageAssembler : IMessageAssembler
{
    /// <summary>草稿副本記錄修訂的標頭；同步核對伺服器上的副本是哪一個修訂時讀它。</summary>
    public const string DraftRevisionHeader = "X-MailDesk-Draft-Revision";

    private const int BoundaryRandomBytes = 16;

    private readonly ContentStore _content;
    private readonly RandomFill _random;

    /// <param name="content">附件內容所在的內容檔案區，也是 <see cref="AssembleToStoreAsync"/> 寫入的地方。</param>
    /// <param name="random">MIME 分界的亂數來源；沒有時使用密碼學等級的來源。測試傳入固定的來源以得到固定的位元組。</param>
    public MessageAssembler(ContentStore content, RandomFill? random = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        _content = content;
        _random = random ?? RandomNumberGenerator.Fill;
    }

    public AssembledMessage Assemble(MessageAssembly message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        Validate(message);
        List<Stream> opened = [];
        try
        {
            using MimeMessage mime = Build(message, opened);
            using var output = new MemoryStream();
            mime.WriteTo(CanonicalMime.CreateFormatOptions(), output, cancellationToken);
            byte[] bytes = output.ToArray();

            // 組裝之後立即以解析再序列化驗證：之後的改動若悄悄破壞了規範形式，在這裡失敗，而不是寄出與快照不同的位元組
            if (!CanonicalMime.IsCanonical(bytes, out string? problem, cancellationToken))
            {
                throw new MessageAssemblyException(MessageAssemblyFailure.NotCanonical, problem!);
            }

            return new AssembledMessage(bytes, Bracketed(message.MessageId), Envelope(message));
        }
        finally
        {
            foreach (Stream stream in opened)
            {
                stream.Dispose();
            }
        }
    }

    public async Task<StoredAssembledMessage> AssembleToStoreAsync(MessageAssembly message, CancellationToken cancellationToken = default)
    {
        AssembledMessage assembled = Assemble(message, cancellationToken);
        StoredContent stored = await _content.WriteAsync(assembled.Bytes, cancellationToken).ConfigureAwait(false);
        return new StoredAssembledMessage(stored.Hash, stored.Length, assembled.MessageId, assembled.Envelope);
    }

    private static void Validate(MessageAssembly message)
    {
        ArgumentNullException.ThrowIfNull(message.From);
        ArgumentNullException.ThrowIfNull(message.Recipients);
        if (Unbracketed(message.MessageId).Length == 0)
        {
            throw new ArgumentException("The message ID is empty.", nameof(message));
        }

        if (message.Purpose == MessageAssemblyPurpose.Submission && !message.Recipients.All.Any())
        {
            throw new ArgumentException("A submission snapshot needs at least one recipient.", nameof(message));
        }

        if (message.Purpose == MessageAssemblyPurpose.DraftCopy && message.DraftRevision <= 0)
        {
            throw new ArgumentException("A draft copy needs a positive revision.", nameof(message));
        }
    }

    /// <summary>MAIL FROM 是寄件者的位址；RCPT TO 是收件者、副本、密件副本的位址，不分大小寫去重並保留第一次出現的寫法。</summary>
    private static SubmissionEnvelope? Envelope(MessageAssembly message)
    {
        if (message.Purpose != MessageAssemblyPurpose.Submission)
        {
            return null;
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> recipients = [];
        foreach (EmailAddress address in message.Recipients.All)
        {
            string value = address.Address.Trim();
            if (seen.Add(value))
            {
                recipients.Add(value);
            }
        }

        return new SubmissionEnvelope(message.From.Address.Trim(), recipients);
    }

    private MimeMessage Build(MessageAssembly message, List<Stream> opened)
    {
        // new MimeMessage() 會自動產生 Date 與以本機電腦名稱為網域的 Message-ID；清空後依固定的順序自己寫入每一個標頭
        var mime = new MimeMessage();
        mime.Headers.Clear();
        mime.From.Add(Mailbox(message.From.DisplayName, message.From.Address));
        if (!string.IsNullOrWhiteSpace(message.From.ReplyTo))
        {
            mime.ReplyTo.Add(Mailbox(null, message.From.ReplyTo));
        }

        mime.To.AddRange(message.Recipients.To.Select(Mailbox));
        mime.Cc.AddRange(message.Recipients.Cc.Select(Mailbox));
        if (message.Purpose == MessageAssemblyPurpose.DraftCopy)
        {
            mime.Bcc.AddRange(message.Recipients.Bcc.Select(Mailbox));
        }

        mime.Headers.Add(HeaderId.Subject, Encoding.UTF8, message.Subject);
        mime.Date = message.Date;
        mime.MessageId = Unbracketed(message.MessageId);
        if (message.InReplyTo is { } inReplyTo && Unbracketed(inReplyTo).Length > 0)
        {
            mime.InReplyTo = Unbracketed(inReplyTo);
        }

        foreach (string reference in message.References.Select(Unbracketed).Where(reference => reference.Length > 0))
        {
            mime.References.Add(reference);
        }

        if (message.Purpose == MessageAssemblyPurpose.DraftCopy)
        {
            mime.Headers.Add(DraftRevisionHeader, message.DraftRevision.ToString(CultureInfo.InvariantCulture));
        }

        mime.MimeVersion = new Version(1, 0);
        mime.Body = Body(message, opened);
        return mime;
    }

    private MimeEntity Body(MessageAssembly message, List<Stream> opened)
    {
        MimeEntity text = Text("plain", message.Text);
        MimeEntity content = text;
        AssemblyAttachment? calendar = message.Attachments.FirstOrDefault(IsCalendarAlternative);
        if (message.Format == DraftFormat.Html)
        {
            IReadOnlySet<string> referenced = DraftDerivation.ReferencedContentIds(message.Html);
            MimeEntity html = Text("html", message.Html);
            List<MimeEntity> images = [];
            HashSet<string> included = new(StringComparer.OrdinalIgnoreCase);
            foreach (AssemblyAttachment attachment in message.Attachments)
            {
                // 同一個 Content-ID 只放一次；文件沒有參照的內嵌圖片不寄出
                if (ContentIdOf(attachment) is { } id && referenced.Contains(id) && included.Add(id))
                {
                    images.Add(Part(attachment, id, opened));
                }
            }

            if (images.Count > 0)
            {
                // type 參數是 multipart/related 必要的參數，標出根部分的類型
                var related = new MultipartRelated();
                related.Boundary = Boundary();
                related.ContentType.Parameters.Add("type", "text/html");
                related.Add(html);
                foreach (MimeEntity image in images)
                {
                    related.Add(image);
                }

                html = related;
            }

            var alternative = new MultipartAlternative();
            alternative.Boundary = Boundary();
            alternative.Add(text);
            alternative.Add(html);
            content = alternative;
        }

        if (calendar is not null)
        {
            // iTIP 的行事曆部分是內文的另一個版本（放在最後，是寄件者最偏好的版本），不是附件
            MultipartAlternative alternative = content as MultipartAlternative ?? new MultipartAlternative { Boundary = Boundary() };
            if (!ReferenceEquals(alternative, content))
            {
                alternative.Add(content);
            }

            alternative.Add(CalendarText(calendar));
            content = alternative;
        }

        List<MimeEntity> attachments =
        [
            .. message.Attachments
                .Where(attachment => ContentIdOf(attachment) is null && !ReferenceEquals(attachment, calendar))
                .Select(attachment => Part(attachment, null, opened)),
        ];
        if (attachments.Count == 0)
        {
            return content;
        }

        var mixed = new Multipart("mixed");
        mixed.Boundary = Boundary();
        mixed.Add(content);
        foreach (MimeEntity attachment in attachments)
        {
            mixed.Add(attachment);
        }

        return mixed;
    }

    private static TextPart Text(string subtype, string value)
    {
        // 換行先統一為 LF，序列化時再一律寫成 CRLF。內文以換行結尾：否則 quoted-printable 的編碼器在最後一行
        // 加上軟換行（行尾的 =），解碼後雖然相同，寄出的內容卻多一個不必要的續行
        string normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (normalized.Length > 0 && normalized[^1] != '\n')
        {
            normalized += "\n";
        }

        var part = new TextPart(subtype) { ContentTransferEncoding = ContentEncoding.QuotedPrintable };
        part.SetText(Encoding.UTF8, normalized);
        return part;
    }

    /// <summary>
    /// 一個 <c>text/calendar</c> 而且帶 <c>method</c> 參數的附件（會議邀請的回覆）：它是 iTIP 的訊息，
    /// 放進 <c>multipart/alternative</c> 成為內文的最後一個版本。使用者加入的 <c>.ics</c> 檔沒有 <c>method</c> 參數，照常是附件。
    /// </summary>
    private static bool IsCalendarAlternative(AssemblyAttachment attachment) =>
        ContentIdOf(attachment) is null
        && ContentType.TryParse(attachment.ContentType, out ContentType? type)
        && type.IsMimeType("text", "calendar")
        && !string.IsNullOrWhiteSpace(type.Parameters["method"]);

    /// <summary>行事曆的文字部分：UTF-8 的 quoted-printable，與其他文字部分相同；<c>method</c> 參數以大寫寫出。</summary>
    private TextPart CalendarText(AssemblyAttachment attachment)
    {
        string method = (ContentType.Parse(attachment.ContentType).Parameters["method"] ?? string.Empty).Trim().ToUpperInvariant();
        string value;
        using (Stream stream = Open(attachment.Content))
        using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            value = reader.ReadToEnd();
        }

        TextPart part = Text("calendar", value);
        part.ContentType.Parameters.Add("method", method);
        return part;
    }

    private MimePart Part(AssemblyAttachment attachment, string? contentId, List<Stream> opened)
    {
        // 參數在加入標頭的當下就依它自己的編碼方式寫成文字，所以先建好完整的 Content-Type 與 Content-Disposition 再交給部分
        ContentType type = ContentType.TryParse(attachment.ContentType, out ContentType? parsed) ? parsed : new ContentType("application", "octet-stream");
        type.Parameters.Remove("name");
        type.Parameters.Add(new Parameter(Encoding.UTF8, "name", attachment.FileName) { EncodingMethod = ParameterEncodingMethod.Rfc2047 });
        var disposition = new ContentDisposition(contentId is null ? ContentDisposition.Attachment : ContentDisposition.Inline);
        disposition.Parameters.Add(new Parameter(Encoding.UTF8, "filename", attachment.FileName) { EncodingMethod = ParameterEncodingMethod.Rfc2231 });

        Stream stream = Open(attachment.Content);
        opened.Add(stream);
        var part = new MimePart(type)
        {
            ContentDisposition = disposition,
            ContentTransferEncoding = ContentEncoding.Base64,
            Content = new MimeContent(stream, ContentEncoding.Unspecified),
        };
        if (contentId is not null)
        {
            part.ContentId = contentId;
        }

        return part;
    }

    private Stream Open(AttachmentContent content)
    {
        if (content.Open is { } open)
        {
            return open();
        }

        if (content.Hash is { } hash && _content.TryOpenRead(hash, out Stream? stream))
        {
            return stream;
        }

        throw new MessageAssemblyException(MessageAssemblyFailure.AttachmentContentMissing, "An attachment's content is not in the content store.");
    }

    private string Boundary()
    {
        // =_ 不會出現在 quoted-printable 與 base64 的內容中；其餘是 128 位元的亂數
        Span<byte> bytes = stackalloc byte[BoundaryRandomBytes];
        _random(bytes);
        return "=_" + Convert.ToHexStringLower(bytes);
    }

    private static string? ContentIdOf(AssemblyAttachment attachment) =>
        attachment.ContentId is { } id && Unbracketed(id) is { Length: > 0 } value ? value : null;

    private static MailboxAddress Mailbox(EmailAddress address) => Mailbox(address.DisplayName, address.Address);

    private static MailboxAddress Mailbox(string? displayName, string address) =>
        new(Encoding.UTF8, displayName?.Trim() ?? string.Empty, address.Trim());

    private static string Unbracketed(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>' ? trimmed[1..^1].Trim() : trimmed;
    }

    private static string Bracketed(string value) => $"<{Unbracketed(value)}>";
}
