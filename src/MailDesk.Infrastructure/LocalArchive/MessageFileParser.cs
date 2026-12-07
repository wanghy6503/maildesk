using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MimeKit;
using EmbeddedMessage = MimeKit.MessagePart;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>
/// 由一個 EML 檔的原始內容解析出的郵件：與同步相同的 MIME 部分與角色、每個部分解除傳輸編碼後的內容，以及原始內容的雜湊。
/// </summary>
/// <param name="Raw">原始內容（檔案的位元組，不改變）。</param>
/// <param name="RawHash">原始內容的 SHA-256（64 個小寫十六進位字元）；本機封存以它識別郵件。</param>
/// <param name="Message">標頭與 MIME 部分；部分編號與 IMAP 的 BODYSTRUCTURE 相同。</param>
/// <param name="Contents">每個部分（依部分編號）解除傳輸編碼後的位元組，不轉換字元集。</param>
/// <param name="Problems">無法正常解讀的地方（只有協定資料，可以寫入日誌）；空的表示沒有問題。</param>
public sealed record ParsedMessageFile(
    ReadOnlyMemory<byte> Raw,
    string RawHash,
    IncomingMessage Message,
    IReadOnlyDictionary<string, byte[]> Contents,
    IReadOnlyList<MessageDataProblem> Problems);

/// <summary>
/// 以 MIME 解析器驗證並解析 EML 檔：不是郵件的內容（沒有任何郵件的標頭，例如一般的文字檔或二進位檔）傳回 <see langword="null"/>。
/// 標頭、MIME 結構與部分的角色經過與同步相同的對應（<see cref="IncomingMessageMapper"/>），所以匯入的郵件與同步取得的郵件
/// 在清單、閱讀、搜尋與歸入討論串上的規則都相同。純函式：不讀寫檔案與資料庫。
/// </summary>
public static class MessageFileParser
{
    /// <summary>EML 檔的大小上限（位元組）：開啟與匯入都先讀進記憶體，超過的檔案不處理。</summary>
    public const long MaxSize = 50L * 1024 * 1024;

    /// <summary>巢狀的上限，與同步判定部分角色的上限相同；更深的結構不展開。</summary>
    private const int MaxDepth = 64;

    /// <summary>一封郵件至少要有其中一個標頭；沒有任何一個的內容不是郵件。</summary>
    private static readonly HeaderId[] MailHeaders =
    [
        HeaderId.From, HeaderId.Sender, HeaderId.Date, HeaderId.MessageId, HeaderId.Subject, HeaderId.To, HeaderId.Received, HeaderId.MimeVersion,
    ];

    private static readonly ParserOptions Options = CreateOptions();

    /// <summary>
    /// 解析原始內容；不是郵件時傳回 <see langword="null"/>。內容不得超過 <see cref="MaxSize"/>（呼叫端先檢查）。
    /// </summary>
    /// <param name="raw">原始內容。</param>
    /// <exception cref="ArgumentException">內容超過 <see cref="MaxSize"/>。</exception>
    public static ParsedMessageFile? Parse(ReadOnlyMemory<byte> raw)
    {
        if (raw.Length > MaxSize)
        {
            throw new ArgumentException("The message file is larger than the limit.", nameof(raw));
        }

        if (raw.IsEmpty)
        {
            return null;
        }

        MimeMessage message;
        try
        {
            using var stream = new MemoryStream(raw.ToArray(), writable: false);
            message = MimeMessage.Load(Options, stream);
        }
        catch (FormatException)
        {
            return null;
        }

        using (message)
        {
            if (!Array.Exists(MailHeaders, header => message.Headers.Contains(header)))
            {
                return null;
            }

            var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            BodyStructurePart? body = message.Body is { } root ? Root(root, contents) : null;
            var summary = new FullMessageSummary
            {
                Uid = 1,
                Size = raw.Length,
                Envelope = Envelope(message),
                Body = body,
                References = [.. message.References],
                ListUnsubscribe = SummaryMapper.RawHeader(message.Headers, SummaryMapper.ListUnsubscribeHeader),
                ListUnsubscribePost = SummaryMapper.RawHeader(message.Headers, SummaryMapper.ListUnsubscribePostHeader),
            };
            MessageMapping mapping = IncomingMessageMapper.Map(summary);
            HashSet<string> sections = [.. mapping.Message.Parts.Select(part => part.Section)];
            return new ParsedMessageFile(
                raw,
                Convert.ToHexStringLower(SHA256.HashData(raw.Span)),
                mapping.Message,
                contents.Where(entry => sections.Contains(entry.Key)).ToDictionary(StringComparer.Ordinal),
                mapping.Problems);
        }
    }

    private static ParserOptions CreateOptions()
    {
        // 與桌面程式啟動時的設定相同：字碼頁的編碼與放寬的單一標頭上限，長的 References 才不會整段消失
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ParserOptions options = ParserOptions.Default.Clone();
        options.MaxHeaderLength = MimeStartup.MaxHeaderLength;
        return options;
    }

    /// <summary>ENVELOPE 的對應：位址（群組語法的成員逐一列出）、主旨、Date（沒有這個標頭時為空）、In-Reply-To 與 Message-ID。</summary>
    private static ImapEnvelope Envelope(MimeMessage message) => new()
    {
        Date = message.Headers.Contains(HeaderId.Date) && message.Date != DateTimeOffset.MinValue ? message.Date : null,
        Subject = message.Subject,
        From = Addresses(message.From),
        Sender = Addresses(message.Sender is { } sender ? new InternetAddressList([sender]) : []),
        ReplyTo = Addresses(message.ReplyTo),
        To = Addresses(message.To),
        Cc = Addresses(message.Cc),
        Bcc = Addresses(message.Bcc),
        InReplyTo = string.IsNullOrWhiteSpace(message.InReplyTo) ? null : message.InReplyTo,
        MessageId = string.IsNullOrWhiteSpace(message.MessageId) ? null : message.MessageId,
    };

    private static List<EnvelopeAddress> Addresses(InternetAddressList list)
    {
        var result = new List<EnvelopeAddress>();
        Add(result, list, group: null);
        return result;

        static void Add(List<EnvelopeAddress> result, InternetAddressList addresses, string? group)
        {
            foreach (InternetAddress address in addresses)
            {
                switch (address)
                {
                    case MailboxAddress mailbox:
                        result.Add(new EnvelopeAddress(string.IsNullOrWhiteSpace(mailbox.Name) ? null : mailbox.Name, mailbox.Address, group));
                        break;
                    case GroupAddress members:
                        Add(result, members.Members, members.Name);
                        break;
                    default:
                        break;
                }
            }
        }
    }

    /// <summary>
    /// 最上層的結構與 IMAP 相同的部分編號：不是多部分的郵件，本文是 <c>1</c>；最上層的多部分是空字串，它的子部分是 <c>1</c>、<c>2</c>…；
    /// 下層的多部分的子部分是上層編號加 <c>.1</c>、<c>.2</c>…。
    /// </summary>
    private static BodyStructurePart Root(MimeEntity root, Dictionary<string, byte[]> contents) =>
        Part(root, root is Multipart ? string.Empty : "1", contents, depth: 0);

    private static BodyStructurePart Part(MimeEntity entity, string section, Dictionary<string, byte[]> contents, int depth)
    {
        ContentType type = entity.ContentType;
        var part = new BodyStructurePart
        {
            PartSpecifier = section,
            MediaType = type.MediaType,
            MediaSubtype = type.MediaSubtype,
            Parameters = [.. type.Parameters.Select(parameter => new HeaderParameter(parameter.Name, parameter.Value))],
            ContentId = entity.ContentId,
            ContentLocation = entity.ContentLocation?.OriginalString,
            Disposition = entity.ContentDisposition is { } disposition
                ? new BodyDisposition(disposition.Disposition, [.. disposition.Parameters.Select(parameter => new HeaderParameter(parameter.Name, parameter.Value))])
                : null,
        };

        switch (entity)
        {
            case Multipart multipart:
                if (depth >= MaxDepth)
                {
                    return part;
                }

                var children = new List<BodyStructurePart>(multipart.Count);
                for (int i = 0; i < multipart.Count; i++)
                {
                    string number = (i + 1).ToString(CultureInfo.InvariantCulture);
                    children.Add(Part(multipart[i], section.Length == 0 ? number : section + "." + number, contents, depth + 1));
                }

                return part with { Children = children };

            case MimePart mime:
                byte[] decoded = Decode(mime);
                if (section.Length > 0)
                {
                    contents[section] = decoded;
                }

                return part with
                {
                    ContentTransferEncoding = TransferEncoding(mime),
                    Octets = mime.Content?.Stream?.Length ?? decoded.Length,
                    FileName = mime.FileName,
                };

            case EmbeddedMessage embedded:
                byte[] bytes = Serialize(embedded);
                if (section.Length > 0)
                {
                    contents[section] = bytes;
                }

                return part with
                {
                    ContentTransferEncoding = TransferEncoding(embedded),
                    Octets = bytes.Length,
                    FileName = embedded.ContentDisposition?.FileName ?? type.Name,
                };

            default:
                return part;
        }
    }

    /// <summary>傳輸編碼的宣告值（修剪、小寫）；沒有宣告時為 <see langword="null"/>，與同步記錄的值相同。</summary>
    private static string? TransferEncoding(MimeEntity entity) =>
        entity.Headers[HeaderId.ContentTransferEncoding] is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim().ToLowerInvariant() : null;

    /// <summary>解除傳輸編碼後的內容；不轉換字元集。</summary>
    private static byte[] Decode(MimePart part)
    {
        if (part.Content is null)
        {
            return [];
        }

        using var buffer = new MemoryStream();
        part.Content.DecodeTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>附在郵件中的另一封郵件，以它自己的標頭與內容寫出，就是下載這個部分會得到的內容。</summary>
    private static byte[] Serialize(EmbeddedMessage part)
    {
        if (part.Message is null)
        {
            return [];
        }

        using var buffer = new MemoryStream();
        part.Message.WriteTo(FormatOptions.Default, buffer);
        return buffer.ToArray();
    }
}
