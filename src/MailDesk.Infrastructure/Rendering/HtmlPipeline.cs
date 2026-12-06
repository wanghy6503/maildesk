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
        // 1 ～ 3. 大小檢查與截斷、解析與上限、消毒
        using PreparedHtml prepared = await PrepareAsync(body, session.Request.Untruncated, session.Conversion is not null, cancellationToken).ConfigureAwait(false);
        outcome.Truncated |= prepared.Truncated;
        if (prepared.NestingTooDeep)
        {
            outcome.Problem(RenderProblemKind.NestingTooDeep);
        }

        IElement root = prepared.Root;

        // 4. 資源改寫與追蹤像素
        await ResourceRewriter.RewriteAsync(root, session, outcome, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        // 5. 引文（以原文偵測：郵件程式寫進郵件的固定文字是協定資料，轉換後就不再相同）
        outcome.HasQuote = QuoteDetector.Mark(root, mayFoldQuote);

        // 6. 自動連結，之後計算文字與網址不符的連結（自動連結的文字就是網址，不會不符）
        AutoLinker.LinkTextNodes(root);
        outcome.DeceptiveLinks = DeceptiveLinks.Count(root);

        // 7. 色彩處理的判斷
        outcome.Colors = ColorClassifier.ClassifyHtml(root, prepared.DeclaresDark, session.Request.Context);

        // 8. 顯示轉換：只處理允許的文字節點與文字屬性；不轉換時這一步不做任何事、也不載入引擎
        if (session.Conversion is { } conversion)
        {
            DomTextConversion.Apply(root, conversion, session.ApplyConversion, prepared.NoTranslate);
        }

        // 9. 序列化：只取 body 的內容；政策、量測與基本樣式的宣告由受信任頁面加在前面
        return root.ChildNodes.ToHtml(MailHtml.Formatter);
    }

    /// <summary>
    /// 截斷、解析、套用元素數與深度的上限並消毒；純文字閱讀與複製內文文字也經過同樣的步驟。
    /// </summary>
    /// <param name="body">內文部分。</param>
    /// <param name="untruncated">不套用大小的截斷。</param>
    /// <param name="collectNoTranslate">在消毒之前記下 <c>translate="no"</c> 的範圍（只有要轉換時才需要）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ContentTooComplexException">解析超過時間上限。</exception>
    public static async Task<PreparedHtml> PrepareAsync(BodyText body, bool untruncated, bool collectNoTranslate, CancellationToken cancellationToken)
    {
        // 1. 大小檢查與截斷
        string html = body.Text;
        bool truncated = false;
        if (!untruncated)
        {
            html = ContentLimits.TruncateHtml(html, out truncated);
        }

        // 2. 解析，套用元素數與深度的上限（先截斷元素，之後的走訪處理的內容較少）
        IHtmlDocument document = await ParseAsync(html, cancellationToken).ConfigureAwait(false);
        try
        {
            if (!untruncated && ContentLimits.LimitElements(document))
            {
                truncated = true;
            }

            bool tooDeep = ContentLimits.LimitDepth(document);
            cancellationToken.ThrowIfCancellationRequested();

            // 消毒器不保留 translate 屬性，所以在消毒之前記下它的範圍
            HashSet<INode>? noTranslate = collectNoTranslate ? DomTextConversion.CollectNoTranslate(document) : null;

            // 3. 消毒
            bool declaresDark = MailSanitizer.Sanitize(document);
            return new PreparedHtml(document, document.Body!, declaresDark, truncated, tooDeep, noTranslate);
        }
        catch
        {
            document.Dispose();
            throw;
        }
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

/// <summary>消毒後的 HTML 內文部分。釋放時釋放文件。</summary>
/// <param name="Document">文件。</param>
/// <param name="Root">消毒後的內容所在的 <c>body</c>。</param>
/// <param name="DeclaresDark">郵件以 <c>meta</c> 宣告支援深色的配色方案。</param>
/// <param name="Truncated">內容超過大小或元素數的上限而被截斷。</param>
/// <param name="NestingTooDeep">巢狀過深的子樹已以它的文字取代。</param>
/// <param name="NoTranslate">消毒之前帶有 <c>translate="no"</c> 的元素與其中的節點；沒有要求或沒有這樣的元素時為 <see langword="null"/>。</param>
internal sealed record PreparedHtml(IHtmlDocument Document, IElement Root, bool DeclaresDark, bool Truncated, bool NestingTooDeep, HashSet<INode>? NoTranslate) : IDisposable
{
    public void Dispose() => Document.Dispose();
}
