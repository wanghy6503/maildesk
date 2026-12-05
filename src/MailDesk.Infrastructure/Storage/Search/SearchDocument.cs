using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>一個已下載的內文部分：內容類型、字元集與解除傳輸編碼後的位元組。</summary>
/// <param name="ContentType">內容類型，例如 <c>text/plain</c>、<c>text/html</c>。</param>
/// <param name="Charset">宣告的字元集名稱；解碼的規則與閱讀時相同（<see cref="BodyTextDecoder"/>）。</param>
/// <param name="Content">內容的位元組，未轉換字元集。</param>
public readonly record struct SearchBodyPart(string ContentType, string? Charset, ReadOnlyMemory<byte> Content)
{
    /// <summary>所屬郵件的識別碼，只用於解碼的日誌。</summary>
    public MessageId Message { get; init; }

    /// <summary>部分編號，只用於解碼的日誌；沒有時為空字串。</summary>
    public string Section { get; init; } = string.Empty;
}

/// <summary>
/// 一封郵件寫入全文索引的欄位，尚未經過索引的正規化（正規化由寫入時依索引分別進行）。
/// 增量維護與重建都以 <see cref="Create"/> 萃取，所以內文仍在本機時兩者的結果相同。
/// </summary>
/// <param name="Subject">主旨。</param>
/// <param name="Sender">From 的名稱與位址。</param>
/// <param name="Recipients">To、Cc、Bcc 的名稱與位址。</param>
/// <param name="Body">內文部分的文字，最多 <see cref="MaxBodyLength"/> 個字元；尚未下載時是空字串。</param>
/// <param name="Attachments">附件的檔名，依部分編號以空白分隔；沒有附件時是空字串。</param>
public sealed record SearchDocument(string Subject, string Sender, string Recipients, string Body, string Attachments)
{
    /// <summary>內文最多索引的字元數。</summary>
    public const int MaxBodyLength = 15_000;

    /// <summary>沒有指定解碼器時使用：解碼的規則相同，只是不記錄沒有照宣告解碼的情形。</summary>
    private static readonly BodyTextDecoder UnloggedDecoder = new(NullLogger<BodyTextDecoder>.Instance);

    /// <summary>
    /// 萃取一封郵件的索引欄位。內文是各內文部分依序解碼後的文字（HTML 去掉標記、指令碼、樣式與文件標題並解碼字元參照），
    /// 連續的空白收斂成一個空白，合計最多 <see cref="MaxBodyLength"/> 個字元。附件檔名去掉前後的空白後以一個空白連接，
    /// 空白的檔名略過。
    /// </summary>
    /// <param name="subject">主旨。</param>
    /// <param name="addresses">郵件的位址。</param>
    /// <param name="bodyParts">已下載的內文部分，依部分編號排列；沒有時內文是空字串。</param>
    /// <param name="attachmentFileNames">角色為附件的部分的檔名，依部分編號排列；沒有時附件欄位是空字串。</param>
    /// <param name="decoder">內文的字元集解碼器；沒有時使用不記錄日誌的解碼器，規則相同。</param>
    public static SearchDocument Create(
        string subject,
        MessageAddresses addresses,
        IEnumerable<SearchBodyPart> bodyParts,
        IEnumerable<string>? attachmentFileNames = null,
        BodyTextDecoder? decoder = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(addresses);
        ArgumentNullException.ThrowIfNull(bodyParts);

        var body = new StringBuilder();
        foreach (SearchBodyPart part in bodyParts)
        {
            if (body.Length >= MaxBodyLength)
            {
                break;
            }

            string text = BodyText(part, decoder);
            if (text.Length == 0)
            {
                continue;
            }

            if (body.Length > 0)
            {
                body.Append(' ');
            }

            body.Append(text);
        }

        return new SearchDocument(
            subject,
            AddressText(addresses.From),
            AddressText([.. addresses.To, .. addresses.Cc, .. addresses.Bcc]),
            Truncate(body.ToString()),
            string.Join(' ', (attachmentFileNames ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())));
    }

    /// <summary>
    /// 一個內文部分的文字：以 <see cref="BodyTextDecoder"/> 依字元集解碼；HTML 以 <see cref="HtmlText.ToPlainText"/> 去掉標記、
    /// 指令碼、樣式與文件標題並解碼字元參照；連續的空白收斂成一個空白。
    /// </summary>
    /// <param name="part">內文部分。</param>
    /// <param name="decoder">字元集解碼器；沒有時使用不記錄日誌的解碼器，規則相同。</param>
    public static string BodyText(SearchBodyPart part, BodyTextDecoder? decoder = null)
    {
        ArgumentNullException.ThrowIfNull(part.ContentType);
        string text = (decoder ?? UnloggedDecoder).Decode(part.Content.Span, part.Charset, part.Message, part.Section ?? string.Empty).Text;
        if (IsHtml(part.ContentType))
        {
            text = HtmlText.ToPlainText(text);
        }

        return CollapseWhitespace(text);
    }

    private static string AddressText(IEnumerable<EmailAddress> addresses)
    {
        var builder = new StringBuilder();
        foreach (EmailAddress address in addresses)
        {
            Append(builder, address.DisplayName);
            Append(builder, address.Address);
        }

        return builder.ToString();

        static void Append(StringBuilder builder, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(value.Trim());
        }
    }

    private static bool IsHtml(string contentType) =>
        contentType.Trim().StartsWith("text/html", StringComparison.OrdinalIgnoreCase);

    private static string CollapseWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static string Truncate(string body)
    {
        if (body.Length <= MaxBodyLength)
        {
            return body;
        }

        // 不把代理字組從中間切開
        int length = char.IsHighSurrogate(body[MaxBodyLength - 1]) ? MaxBodyLength - 1 : MaxBodyLength;
        return body[..length];
    }
}
