using System.Text;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using MailDesk.Core.Compose;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Rendering;

namespace MailDesk.Infrastructure.Compose;

/// <summary>
/// 引文與再次寄送匯入的來源內容：HTML 經內容管線的消毒（與閱讀相同的大小、深度上限與允許清單），
/// 內嵌圖片保留 <c>cid:</c> 參照（顯示時才由安全渲染服務換成 <c>data:</c> 網址）；純文字來自來源的純文字部分，
/// 來源只有 HTML 時由消毒後的文件依區塊轉成文字。
/// </summary>
internal static class QuoteContent
{
    /// <summary>區塊元素：前後各換一行。</summary>
    private static readonly HashSet<string> BlockElements = new(StringComparer.Ordinal)
    {
        "address", "blockquote", "center", "dd", "details", "div", "dl", "dt", "figcaption", "figure", "h1", "h2", "h3", "h4",
        "h5", "h6", "hr", "li", "ol", "p", "pre", "summary", "table", "tbody", "tfoot", "thead", "tr", "ul", "caption",
    };

    /// <summary>
    /// 由來源的內文部分取得引文的內容：HTML 部分依序消毒後串接，純文字取自純文字部分（沒有時由 HTML 轉換）。
    /// 沒有任何內文時兩者都是空字串。
    /// </summary>
    public static async Task<QuoteSource> FromBodiesAsync(IReadOnlyList<BodyText> bodies, CancellationToken cancellationToken)
    {
        var html = new StringBuilder();
        var htmlText = new StringBuilder();
        foreach (BodyText body in bodies.Where(b => b.Format == BodyTextFormat.Html))
        {
            (string Html, string Text)? sanitized = await SanitizeAsync(body.Text, cancellationToken).ConfigureAwait(false);
            if (sanitized is { } part)
            {
                html.Append(part.Html);
                AppendParagraph(htmlText, part.Text);
            }
        }

        var plain = new StringBuilder();
        foreach (BodyText body in bodies.Where(b => b.Format == BodyTextFormat.PlainText))
        {
            AppendParagraph(plain, body.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n'));
        }

        return new QuoteSource(html.ToString(), plain.Length > 0 ? plain.ToString() : htmlText.ToString());
    }

    /// <summary>
    /// 消毒一段 HTML：截斷到大小上限、有時間上限地解析、套用元素數與深度的上限與允許清單；
    /// 傳回 <c>body</c> 的內容與它的文字。結構複雜到無法在時間上限內解析時為 <see langword="null"/>。
    /// </summary>
    public static async Task<(string Html, string Text)?> SanitizeAsync(string html, CancellationToken cancellationToken)
    {
        string truncated = ContentLimits.TruncateHtml(html, out _);
        IHtmlDocument document;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            limit.CancelAfter(ContentLimits.ParseTimeLimit);
            try
            {
                document = await MailHtml.Parser.ParseDocumentAsync(truncated, limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }

        using (document)
        {
            ContentLimits.LimitElements(document);
            ContentLimits.LimitDepth(document);
            MailSanitizer.Sanitize(document);
            IElement body = document.Body!;
            return (body.ChildNodes.ToHtml(MailHtml.Formatter), ToText(body));
        }
    }

    /// <summary>消毒後的文件轉成文字：區塊元素與 <c>br</c> 換行，連續的空白合併（<c>pre</c> 之中保留），樣式與圖片不輸出。</summary>
    private static string ToText(IElement root)
    {
        var text = new StringBuilder();
        Append(root, text, preformatted: false);
        string[] lines = text.ToString().Split('\n').Select(line => line.TrimEnd()).ToArray();

        // 連續的空行合併成一行，前後的空行去掉
        var result = new StringBuilder();
        bool blank = false;
        foreach (string line in lines)
        {
            if (line.Length == 0)
            {
                blank = result.Length > 0;
                continue;
            }

            if (result.Length > 0)
            {
                result.Append(blank ? "\n\n" : "\n");
            }

            result.Append(line.TrimStart());
            blank = false;
        }

        return result.ToString();
    }

    private static void Append(INode node, StringBuilder text, bool preformatted)
    {
        foreach (INode child in node.ChildNodes)
        {
            switch (child)
            {
                case IText leaf:
                    AppendText(text, leaf.Data, preformatted);
                    break;
                case IElement element when element.LocalName is "style" or "img":
                    break;
                case IElement element when element.LocalName == "br":
                    text.Append('\n');
                    break;
                case IElement element when element.LocalName is "td" or "th":
                    Append(element, text, preformatted);
                    text.Append(' ');
                    break;
                case IElement element when BlockElements.Contains(element.LocalName):
                    text.Append('\n');
                    Append(element, text, preformatted || element.LocalName == "pre");
                    text.Append('\n');
                    break;
                default:
                    Append(child, text, preformatted);
                    break;
            }
        }
    }

    private static void AppendText(StringBuilder text, string data, bool preformatted)
    {
        if (preformatted)
        {
            text.Append(data.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
            return;
        }

        foreach (char c in data)
        {
            if (char.IsWhiteSpace(c))
            {
                if (text.Length > 0 && text[^1] is not (' ' or '\n'))
                {
                    text.Append(' ');
                }
            }
            else
            {
                text.Append(c);
            }
        }
    }

    private static void AppendParagraph(StringBuilder text, string paragraph)
    {
        if (paragraph.Length == 0)
        {
            return;
        }

        if (text.Length > 0)
        {
            text.Append('\n');
        }

        text.Append(paragraph);
    }
}
