using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using MailDesk.Core.Reading;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// HTML 內文部分的管線。步驟的順序固定，每一步都在同一棵文件樹上進行，序列化之後不再修改：
/// 大小檢查與截斷、解析與深度及元素數的上限、消毒、資源改寫與追蹤像素、引文、自動連結、色彩處理的判斷、
/// 顯示轉換、序列化。
/// </summary>
internal static class HtmlPipeline
{
    /// <summary>處理一個 HTML 內文部分，傳回它在框架文件中的內容。</summary>
    /// <param name="body">內文部分。</param>
    /// <param name="session">這封郵件的共用狀態。</param>
    /// <param name="outcome">這個部分的結果。</param>
    /// <param name="mayFoldQuote">這是最後一個有內容的部分，它的末端引文才是整封郵件的末端引文。</param>
    /// <param name="cancellationToken">取消。</param>
    public static async Task<string> RenderAsync(
        BodyText body,
        RenderSession session,
        PartOutcome outcome,
        bool mayFoldQuote,
        CancellationToken cancellationToken)
    {
        // 1. 大小檢查與截斷
        string html = body.Text;
        if (!session.Request.Untruncated)
        {
            html = ContentLimits.TruncateHtml(html, out bool truncated);
            outcome.Truncated |= truncated;
        }

        // 2. 解析，套用元素數與深度的上限（先截斷元素，之後的走訪處理的內容較少）
        using IHtmlDocument document = await ParseAsync(html, cancellationToken).ConfigureAwait(false);
        if (!session.Request.Untruncated && ContentLimits.LimitElements(document))
        {
            outcome.Truncated = true;
        }

        if (ContentLimits.LimitDepth(document))
        {
            outcome.Problem(RenderProblemKind.NestingTooDeep);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 3. 消毒
        bool declaresDarkByMeta = MailSanitizer.Sanitize(document);
        IElement root = document.Body!;

        // 4. 資源改寫與追蹤像素
        await ResourceRewriter.RewriteAsync(root, session, outcome, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        // 5. 引文
        outcome.HasQuote = QuoteDetector.Mark(root, mayFoldQuote);

        // 6. 自動連結，之後計算文字與網址不符的連結（自動連結的文字就是網址，不會不符）
        AutoLinker.LinkTextNodes(root);
        outcome.DeceptiveLinks = DeceptiveLinks.Count(root);

        // 7. 色彩處理的判斷
        outcome.Colors = ColorClassifier.ClassifyHtml(root, declaresDarkByMeta, session.Request.Context);

        // 8. 顯示轉換只處理文字節點；目前沒有任何轉換（簡繁轉換之後在這裡接上）

        // 9. 序列化：只取 body 的內容；政策、量測與基本樣式的宣告由受信任頁面加在前面
        return root.ChildNodes.ToHtml(MailHtml.Formatter);
    }

    /// <summary>
    /// 以有時間上限的方式解析。HTML 解析器處理某些結構時的工作量與內容大小不成比例：極深的區塊巢狀使每個標籤都要掃描整個
    /// 開啟中元素的堆疊，屬性各不相同而沒有結束的格式元素讓每段文字都要重建它們（幾十 KB 就能產生上百萬個元素），
    /// 這些都在大小上限之內。超過時間上限時放棄這個部分。
    /// </summary>
    private static async Task<IHtmlDocument> ParseAsync(string html, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ContentLimits.ParseTimeLimit);
        try
        {
            return await MailHtml.Parser.ParseDocumentAsync(html, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ContentTooComplexException();
        }
    }
}
