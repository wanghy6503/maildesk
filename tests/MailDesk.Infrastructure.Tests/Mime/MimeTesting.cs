using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using MimeKit.Utils;
using MessagePart = MailDesk.Infrastructure.Storage.Mail.MessagePart;

namespace MailDesk.Infrastructure.Tests.Mime;

/// <summary>
/// MIME 測試共用的工具：組出樣本的原始內容，以 MimeKit 解析後轉成 IMAP 配接器的完整摘要
/// （模擬伺服器的 BODYSTRUCTURE 與 ENVELOPE，以及 MailKit 對參數的解碼），模擬按部分下載，並把對應結果寫成快照文字。
/// </summary>
internal static class MimeTesting
{
    public static readonly Encoding Big5 = CodePagesEncodingProvider.Instance.GetEncoding("big5")!;
    public static readonly Encoding Gb18030 = CodePagesEncodingProvider.Instance.GetEncoding("gb18030")!;
    public static readonly Encoding Korean = CodePagesEncodingProvider.Instance.GetEncoding(949)!;
    public static readonly Encoding ShiftJis = CodePagesEncodingProvider.Instance.GetEncoding(932)!;
    public static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    /// <summary>
    /// MimeKit 在第一次用到字元集時就決定能用哪些編碼，所以在這個測試組件的任何程式碼執行之前登錄字碼頁，
    /// 與桌面程式啟動時的做法相同。
    /// </summary>
    [ModuleInitializer]
    internal static void RegisterCodePages() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>RFC 2047 的 B 編碼字。</summary>
    public static string Word(Encoding encoding, string charset, string text) =>
        $"=?{charset}?B?{Convert.ToBase64String(encoding.GetBytes(text))}?=";

    /// <summary>base64，每 76 個字元換行（CRLF）。</summary>
    public static string Base64(Encoding encoding, string text) => Base64(encoding.GetBytes(text));

    public static string Base64(byte[] bytes) =>
        Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks);

    /// <summary>quoted-printable：可列印的 ASCII 原樣、其他位元組以 =XX 表示，超過 73 個字元時以軟換行折行。</summary>
    public static string QuotedPrintable(Encoding encoding, string text)
    {
        var builder = new StringBuilder();
        int line = 0;
        foreach (byte b in encoding.GetBytes(text))
        {
            string piece = b is >= 33 and <= 126 and not (byte)'=' || b == ' '
                ? ((char)b).ToString()
                : "=" + b.ToString("X2", CultureInfo.InvariantCulture);
            if (line + piece.Length > 73)
            {
                builder.Append("=\r\n");
                line = 0;
            }

            builder.Append(piece);
            line += piece.Length;
        }

        return builder.ToString();
    }

    /// <summary>RFC 2231 的百分比編碼：英數字與 <c>.-_</c> 原樣，其他位元組以 %XX 表示。</summary>
    public static string Percent(Encoding encoding, string text)
    {
        var builder = new StringBuilder();
        foreach (byte b in encoding.GetBytes(text))
        {
            builder.Append(b < 0x80 && (char.IsAsciiLetterOrDigit((char)b) || b is (byte)'.' or (byte)'-' or (byte)'_')
                ? ((char)b).ToString()
                : "%" + b.ToString("X2", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    /// <summary>
    /// 以 UTF-8 編碼的原始郵件（樣本的非 ASCII 內容都已編碼，只有 8bit 的樣本含 UTF-8 文字）解析成 MimeKit 的郵件。
    /// 換行一律改成協定使用的 CRLF，與伺服器上保存的內容相同。
    /// </summary>
    public static MimeMessage Parse(string raw) => Parse(Encoding.UTF8.GetBytes(raw.ReplaceLineEndings("\r\n")));

    public static MimeMessage Parse(byte[] raw) => MimeMessage.Load(new MemoryStream(raw));

    /// <summary>
    /// 模擬伺服器回傳的完整摘要：ENVELOPE 取自解碼後的標頭（群組語法展開成成員），BODYSTRUCTURE 由 MIME 結構推得：
    /// 部分編號依 IMAP 的規則（不是多部分的郵件，本文是 1），參數是 MimeKit 解碼後的值（MailKit 解析 BODYSTRUCTURE 也由 MimeKit 解碼），
    /// Content-ID 保留角括號，八位元組數是部分傳輸編碼後的位元組數，檔名是 Content-Disposition 的 filename、沒有時取 Content-Type 的 name。
    /// </summary>
    public static FullMessageSummary Summary(MimeMessage message, uint uid = 1) => new()
    {
        Uid = uid,
        Envelope = new ImapEnvelope
        {
            Date = message.Headers[HeaderId.Date] is { } date && DateUtils.TryParse(date, out DateTimeOffset parsed) ? parsed : null,
            Subject = message.Headers.Contains(HeaderId.Subject) ? message.Subject : null,
            From = Addresses(message.From),
            Sender = Addresses(message.Sender is null ? [] : [message.Sender]),
            ReplyTo = Addresses(message.ReplyTo),
            To = Addresses(message.To),
            Cc = Addresses(message.Cc),
            Bcc = Addresses(message.Bcc),
            InReplyTo = message.InReplyTo,
            MessageId = message.MessageId,
        },
        Body = Structure(BodyOf(message), BodyOf(message) is Multipart ? string.Empty : "1"),
        References = [.. message.References],
        Size = Bytes(message).Length,
    };

    /// <summary>模擬按部分下載：部分在伺服器上的原始位元組（尚未解除傳輸編碼）。</summary>
    public static byte[] Download(MimeMessage message, string section)
    {
        MimeEntity entity = BodyOf(message);
        if (entity is Multipart)
        {
            foreach (string number in section.Split('.'))
            {
                entity = ((Multipart)entity)[int.Parse(number, CultureInfo.InvariantCulture) - 1];
            }
        }

        return Encoded(entity);
    }

    /// <summary>
    /// 對應結果的快照文字：主旨、寄件者、每個部分（編號、類型、角色、字元集、檔名、Content-ID），
    /// 每個內文部分依記錄的資料下載、解除傳輸編碼、解碼成文字（空白合併），最後是資料問題。
    /// </summary>
    public static string Render(MessageMapping mapping, MimeMessage source, FullMessageSummary summary)
    {
        var lines = new List<string>
        {
            $"subject: {mapping.Message.Subject}",
            $"from: {string.Join(", ", mapping.Message.Addresses.From.Select(Format))}",
        };
        foreach (MessagePart part in mapping.Message.Parts)
        {
            var line = new StringBuilder($"{part.Section} {part.ContentType} {part.Role}");
            line.Append(part.Charset is null ? string.Empty : $" charset={part.Charset}");
            line.Append(part.FileName is null ? string.Empty : $" file={part.FileName}");
            line.Append(part.ContentId is null ? string.Empty : $" cid={part.ContentId}");
            lines.Add(line.ToString());
        }

        var decoder = new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance);
        foreach (MessagePart part in mapping.Message.Parts.Where(p => p.Role == PartRole.Body))
        {
            DecodedText text = decoder.Decode(DecodedContent(source, summary, part.Section), part.Charset, new MessageId(1), part.Section);
            lines.Add($"body {part.Section} {text.Charset} {text.Decision}: {MessageSnippet.FromBody([new DecodedBodyPart(part.ContentType, text.Text)])}");
        }

        lines.AddRange(mapping.Problems.Select(p => $"problem: {p.Issue} {p.Section} {p.Detail}".TrimEnd()));
        return string.Join("\n", lines);
    }

    /// <summary>下載一個部分並以 BODYSTRUCTURE 記錄的傳輸編碼解碼，就是內容檔案會保存的位元組。</summary>
    public static byte[] DecodedContent(MimeMessage source, FullMessageSummary summary, string section)
    {
        BodyStructurePart part = Find(summary.Body!, section);
        using Stream decoding = TransferDecoding.Open(new MemoryStream(Download(source, section)), part.ContentTransferEncoding);
        using var decoded = new MemoryStream();
        decoding.CopyTo(decoded);
        return decoded.ToArray();
    }

    public static BodyStructurePart Find(BodyStructurePart root, string section) =>
        FindOrNull(root, section) ?? throw new InvalidOperationException($"The structure has no part {section}.");

    private static BodyStructurePart? FindOrNull(BodyStructurePart part, string section) =>
        part.PartSpecifier == section
            ? part
            : part.Children.Select(child => FindOrNull(child, section)).FirstOrDefault(found => found is not null);

    private static string Format(EmailAddress address) =>
        address.DisplayName is null ? address.Address : $"{address.DisplayName} <{address.Address}>";

    private static BodyStructurePart Structure(MimeEntity entity, string section)
    {
        ContentType type = entity.ContentType;
        var part = new BodyStructurePart
        {
            PartSpecifier = section,
            MediaType = type.MediaType,
            MediaSubtype = type.MediaSubtype,
            Parameters = [.. type.Parameters.Select(p => new HeaderParameter(p.Name, p.Value))],
            Disposition = entity.ContentDisposition is { } disposition
                ? new BodyDisposition(disposition.Disposition, [.. disposition.Parameters.Select(p => new HeaderParameter(p.Name, p.Value))])
                : null,
        };
        if (entity is Multipart multipart)
        {
            return part with
            {
                Children = [.. multipart.Select((child, i) => Structure(child, section.Length == 0 ? $"{i + 1}" : $"{section}.{i + 1}"))],
            };
        }

        return part with
        {
            ContentId = entity.ContentId is { } id ? $"<{id}>" : null,
            ContentTransferEncoding = entity.Headers[HeaderId.ContentTransferEncoding]?.Trim(),
            Octets = Encoded(entity).Length,
            FileName = entity.ContentDisposition?.FileName ?? type.Name,
        };
    }

    private static byte[] Encoded(MimeEntity entity)
    {
        switch (entity)
        {
            case MimePart { Content.Stream: { } source }:
                using (var content = new MemoryStream())
                {
                    source.Position = 0;
                    source.CopyTo(content);
                    return content.ToArray();
                }

            case MimeKit.MessagePart { Message: { } inner }:
                return Bytes(inner);
            default:
                throw new InvalidOperationException($"A {entity.ContentType.MimeType} part has no content of its own.");
        }
    }

    private static MimeEntity BodyOf(MimeMessage message) => message.Body ?? throw new InvalidOperationException("The sample has no body.");

    private static byte[] Bytes(MimeMessage message)
    {
        FormatOptions options = FormatOptions.Default.Clone();
        options.NewLineFormat = NewLineFormat.Dos;
        using var stream = new MemoryStream();
        message.WriteTo(options, stream);
        return stream.ToArray();
    }

    private static List<EnvelopeAddress> Addresses(IEnumerable<InternetAddress> list)
    {
        var result = new List<EnvelopeAddress>();
        foreach (InternetAddress address in list)
        {
            switch (address)
            {
                case MailboxAddress mailbox:
                    result.Add(new EnvelopeAddress(string.IsNullOrEmpty(mailbox.Name) ? null : mailbox.Name, mailbox.Address));
                    break;
                case GroupAddress group:
                    result.AddRange(group.Members.OfType<MailboxAddress>().Select(m => new EnvelopeAddress(string.IsNullOrEmpty(m.Name) ? null : m.Name, m.Address, group.Name)));
                    break;
                default:
                    break;
            }
        }

        return result;
    }
}
