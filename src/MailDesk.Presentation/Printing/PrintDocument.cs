using System.Globalization;
using System.Net;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Printing;

/// <summary>列印的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class PrintStrings
{
    private PrintStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<PrintStrings>();
}

/// <summary>要列印的一封郵件：標頭取自郵件，內文是閱讀區目前顯示的框架內容（同一次內容管線的結果）。</summary>
/// <param name="Message">郵件的標頭。</param>
/// <param name="Rendered">閱讀區目前的框架內容：消毒、資源政策、台灣繁體顯示與遠端內容的放行都與畫面上相同。</param>
public sealed record PrintableMessage(ThreadMessage Message, RenderedMessage Rendered)
{
    /// <summary>
    /// 末端引文在閱讀區此刻是否摺疊（含使用者在閱讀頁上暫時展開或摺疊的結果）；
    /// 沒有指定時為 <see langword="null"/>，依內容管線的預設。
    /// </summary>
    public bool? QuoteCollapsed { get; init; }
}

/// <summary>一次列印的內容。</summary>
/// <param name="Subject">討論串的主旨（畫面上顯示的文字）；沒有主旨時是空字串。</param>
/// <param name="Messages">依顯示順序的郵件；至少一封。</param>
public sealed record PrintableThread(string Subject, IReadOnlyList<PrintableMessage> Messages);

/// <summary>
/// 產生列印文件：一份不含任何指令碼、表單與 MailDesk 介面元素的 HTML。每封郵件上方印出主旨、寄件者、收件者、副本與日期，
/// 郵件之間分頁。
/// </summary>
/// <remarks>
/// <para>
/// 每封郵件的內容放在自己的宣告式影子根（<c>&lt;template shadowrootmode&gt;</c>）中：郵件自己的樣式元素只作用在自己的內容，
/// 不會影響其他郵件與印出的標頭；影子根由解析器建立，不需要指令碼。不使用框架，因為框架的內容在列印時不會跨頁延續。
/// </para>
/// <para>
/// 郵件內容是內容管線消毒後重新序列化的結果：文字中的角括號已被跳脫，<c>template</c> 與指令碼元素都已移除，
/// 所以內容無法結束影子根或在它之外加入元素。標頭的文字（主旨、名稱、位址）一律以 HTML 跳脫後寫入。
/// </para>
/// <para>
/// 紙面一律是白底黑字的原色：閱讀區的深色主題與以主題配色顯示的處理不適用於紙張。宣告支援深色的郵件以淺色配色方案呈現。
/// 末端引文與閱讀區此刻的狀態相同：摺疊的不印出，使用者在閱讀頁上展開的照常印出。
/// </para>
/// </remarks>
public static class PrintDocument
{
    /// <summary>
    /// 列印文件自己的內容安全政策，放在文件的最前面，也由列印主機以回應標頭送出：不能取得任何資源，圖片只能是文件中的
    /// <c>data:</c> 網址，樣式只能是行內的，沒有表單的送出目標與基底網址。
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'";

    /// <summary>每封郵件的區段帶的類別；測試與列印樣式以它找到郵件。</summary>
    public const string MessageClass = "md-print-message";

    private const string DocumentStyle =
        "@page{margin:16mm 14mm}"
        + "html{color-scheme:light;background:#ffffff;color:#000000}"
        + "body{margin:0;font-family:'Segoe UI','Microsoft JhengHei UI','Microsoft JhengHei',sans-serif;font-size:11pt;line-height:1.5}"
        + "." + MessageClass + "{break-before:page}"
        + "." + MessageClass + ":first-of-type{break-before:auto}"
        + ".md-print-header{margin:0 0 12pt;padding:0 0 6pt;border-bottom:1px solid #808080;break-inside:avoid}"
        + ".md-print-subject{margin:0 0 6pt;font-size:15pt;font-weight:600;overflow-wrap:anywhere}"
        + ".md-print-fields{border-collapse:collapse}"
        + ".md-print-fields th{padding:1pt 10pt 1pt 0;font-weight:600;text-align:start;vertical-align:top;white-space:nowrap}"
        + ".md-print-fields td{padding:1pt 0;overflow-wrap:anywhere}"
        + ".md-print-content{display:block;position:relative}";

    private const string ContentStyle =
        ":host{display:block;color-scheme:light;background:#ffffff;color:#000000;font-size:16px;line-height:1.625;overflow-wrap:break-word}";

    private const string HiddenQuoteStyle = ".md-quote{display:none!important}";

    /// <summary>產生列印文件。</summary>
    /// <param name="thread">要列印的郵件；至少一封。</param>
    /// <param name="zone">日期顯示的時區。</param>
    /// <param name="language">文件的語言（介面語言）。</param>
    /// <exception cref="ArgumentException">沒有任何郵件。</exception>
    public static string Build(PrintableThread thread, TimeZoneInfo zone, CultureInfo language)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(language);
        if (thread.Messages.Count == 0)
        {
            throw new ArgumentException("There must be at least one message to print.", nameof(thread));
        }

        StringTable text = PrintStrings.Table;
        string subject = thread.Subject.Length > 0 ? thread.Subject : text["NoSubject"];
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"").Append(Encode(language.Name.Length > 0 ? language.Name : "en")).Append("\"><head><meta charset=\"utf-8\">")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(Encode(ContentSecurityPolicy)).Append("\">")
            .Append("<meta name=\"referrer\" content=\"no-referrer\">")
            .Append("<title>").Append(Encode(subject)).Append("</title>")
            .Append("<style>").Append(DocumentStyle).Append("</style></head><body>");

        foreach (PrintableMessage message in thread.Messages)
        {
            html.Append("<section class=\"").Append(MessageClass).Append("\"><header class=\"md-print-header\">")
                .Append("<h1 class=\"md-print-subject\">").Append(Encode(subject)).Append("</h1><table class=\"md-print-fields\">");
            Field(html, text["Header.From"], Address(message.Message.From, text));
            Field(html, text["Header.To"], Addresses(message.Message.To, text));
            if (message.Message.Cc.Count > 0)
            {
                Field(html, text["Header.Cc"], Addresses(message.Message.Cc, text));
            }

            Field(html, text["Header.Date"], ThreadRowText.FullTime(message.Message.Date, zone));
            html.Append("</table></header><div class=\"md-print-content\"><template shadowrootmode=\"open\"><style>")
                .Append(ContentStyle);
            if (message.Rendered.HasQuote && (message.QuoteCollapsed ?? message.Rendered.QuoteFoldedByDefault))
            {
                html.Append(HiddenQuoteStyle);
            }

            html.Append("</style><div class=\"md-print-body\">").Append(message.Rendered.FrameContent).Append("</div></template></div></section>");
        }

        html.Append("</body></html>");
        return html.ToString();
    }

    private static void Field(StringBuilder html, string label, string value)
    {
        if (value.Length == 0)
        {
            return;
        }

        html.Append("<tr><th scope=\"row\">").Append(Encode(label)).Append("</th><td>").Append(Encode(value)).Append("</td></tr>");
    }

    private static string Addresses(IReadOnlyList<EmailAddress> addresses, StringTable text) =>
        string.Join(text["AddressSeparator"], addresses.Select(address => Address(address, text)));

    private static string Address(EmailAddress address, StringTable text) =>
        string.IsNullOrWhiteSpace(address.DisplayName) || address.DisplayName == address.Address
            ? address.Address
            : text.Format("AddressWithName", address.DisplayName, address.Address);

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
