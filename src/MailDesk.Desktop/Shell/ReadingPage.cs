using System.Globalization;
using System.Net;
using System.Text;
using MailDesk.Presentation.Reading;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 閱讀區網頁的內容。頁面隨應用程式內附、不含任何指令碼，版面與顏色全部取自主題服務傳入的 CSS 變數。
/// 郵件的每一段文字都以跳脫後的文字插入，內文不論原始格式一律當作純文字顯示。
/// </summary>
internal static class ReadingPage
{
    // 內容靠左而不是置中：窗格很寬時，郵件的寄件者仍然與 WPF 標頭的主旨對齊同一條線
    private const string Styles = """
          html, body { margin: 0; }
          body {
            background: var(--md-surface-content);
            color: var(--md-text-primary);
            font-family: var(--md-font-family-ui);
            font-size: var(--md-font-body-size);
            line-height: var(--md-font-body-line-height);
            padding: var(--md-space-16) var(--md-space-24) var(--md-space-32);
          }
          .thread { max-width: var(--md-reading-content-max-width); }
          article { padding: var(--md-space-16) 0; border-top: var(--md-stroke-hairline) solid var(--md-border-subtle); }
          article:first-of-type { border-top: 0; }
          .from { font-weight: var(--md-font-body-strong-weight); }
          .meta { display: flex; justify-content: space-between; gap: var(--md-space-16); color: var(--md-text-secondary); font-size: var(--md-font-body-small-size); line-height: var(--md-font-body-small-line-height); }
          .body { margin-top: var(--md-space-12); white-space: pre-wrap; overflow-wrap: anywhere; }
          .unavailable { color: var(--md-text-secondary); font-style: italic; }
        """;

    /// <summary>沒有內容時的頁面：只有與閱讀窗格相同的底色，不出現白底的閃爍。</summary>
    public static string Blank() => Page(string.Empty);

    /// <summary>目前討論串的全部郵件；收合的郵件只顯示寄件者與時間。</summary>
    public static string Render(IEnumerable<MessageViewModel> messages)
    {
        var body = new StringBuilder("<div class=\"thread\">");
        foreach (MessageViewModel message in messages)
        {
            body.Append("<article><div class=\"from\">")
                .Append(Escape(message.Sender))
                .Append("</div><div class=\"meta\"><span>")
                .Append(Escape(message.SenderAddress))
                .Append("</span><span>")
                .Append(Escape(message.FullTimeText))
                .Append("</span></div>");

            if (message.IsExpanded)
            {
                body.Append(message.Body is { } text
                    ? $"<div class=\"body\">{Escape(text)}</div>"
                    : $"<div class=\"body unavailable\">{Escape(message.BodyUnavailableText ?? string.Empty)}</div>");
            }

            body.Append("</article>");
        }

        return Page(body.Append("</div>").ToString());
    }

    /// <summary>閱讀內容的最大寬度是版面 token，不在傳給頁面的 CSS 變數中，由這裡補上。</summary>
    private static string ContentWidthVariable() =>
        ":root { --md-reading-content-max-width: "
        + LayoutTokens.Get("Md.Layout.ReadingContentMaxWidth").ToString("0.###", CultureInfo.InvariantCulture)
        + "px; }";

    private static string Page(string content) => $"""
        <!doctype html>
        <html lang="{CultureInfo.CurrentUICulture.Name}">
        <head>
        <meta charset="utf-8">
        <style>
        {ContentWidthVariable()}
        {Styles}
        </style>
        </head>
        <body>{content}</body>
        </html>
        """;

    private static string Escape(string text) => WebUtility.HtmlEncode(text);
}
