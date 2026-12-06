using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using MailDesk.Core.Reading;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 純文字內文部分：文字全部成為文字節點（不解讀任何標記），保留空白與換行並自動換行，自動連結網址與電子郵件位址，
/// 末端連續以「&gt;」開頭的行（加上它前面的歸屬行）是引文。不解讀 <c>format=flowed</c>。
/// </summary>
internal static class PlainTextPipeline
{
    /// <summary>純文字內容的外層元素的類別。</summary>
    public const string PlainClass = "md-plain";

    // 外層元素自己的樣式：保留空白與換行，過長的字也會換行
    private const string PlainStyle = "white-space: pre-wrap; overflow-wrap: anywhere";

    /// <summary>處理一個純文字內文部分，傳回它在框架文件中的內容。</summary>
    /// <param name="body">內文部分。</param>
    /// <param name="untruncated">不套用大小的截斷。</param>
    /// <param name="mayFoldQuote">這是最後一個有內容的部分，它的末端引文才是整封郵件的末端引文。</param>
    /// <param name="outcome">這個部分的結果。</param>
    /// <param name="conversion">這封郵件的轉換；不轉換時為 <see langword="null"/>。引文與連結以原文判斷之後才轉換文字節點。</param>
    /// <param name="applyConversion">把轉換後的文字寫進結果；否則只判斷會不會改變。</param>
    public static string Render(BodyText body, bool untruncated, bool mayFoldQuote, PartOutcome outcome, TextConversionSession? conversion = null, bool applyConversion = false)
    {
        string text = body.Text;
        if (!untruncated)
        {
            text = ContentLimits.TruncateText(text, out bool truncated);
            outcome.Truncated |= truncated;
        }

        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        int quoteStart = mayFoldQuote ? TrailingQuoteStart(lines) : -1;

        using IHtmlDocument document = MailHtml.Parser.ParseDocument(string.Empty);
        IElement container = document.CreateElement("div");
        container.ClassList.Add(PlainClass);
        container.SetAttribute("style", PlainStyle);
        if (quoteStart < 0)
        {
            AppendLines(container, lines, endWithNewline: false);
        }
        else
        {
            // 引文之前的每一行（含最後一行）都以換行結束；區塊之前結尾的換行不會多出一行，所以引文前的空白行照原樣保留
            AppendLines(container, lines.AsSpan(..quoteStart), endWithNewline: true);
            IElement quote = document.CreateElement("div");
            quote.ClassList.Add(QuoteDetector.QuoteClass);
            AppendLines(quote, lines.AsSpan(quoteStart..), endWithNewline: false);
            container.AppendChild(quote);
            outcome.HasQuote = true;
        }

        if (conversion is not null)
        {
            DomTextConversion.Apply(container, conversion, applyConversion, noTranslate: null);
        }

        return container.ToHtml(MailHtml.Formatter);
    }

    /// <summary>
    /// 末端引文開始的行：結尾連續以「&gt;」開頭的行（之間可以有空白行），加上緊接在前的歸屬行。
    /// 沒有末端引文，或引文之前沒有任何非空白的內容（整封都是引文）時為 -1。
    /// </summary>
    private static int TrailingQuoteStart(string[] lines)
    {
        int end = lines.Length;
        while (end > 0 && string.IsNullOrWhiteSpace(lines[end - 1]))
        {
            end--;
        }

        int start = end;
        while (start > 0 && (IsQuoted(lines[start - 1]) || string.IsNullOrWhiteSpace(lines[start - 1])))
        {
            start--;
        }

        // 引文從第一個「>」行開始，前面的空白行不算
        while (start < end && !IsQuoted(lines[start]))
        {
            start++;
        }

        if (start == end)
        {
            return -1;
        }

        int previous = PreviousNonBlank(lines, start);
        if (previous >= 0 && QuoteDetector.IsAttribution(lines[previous]))
        {
            start = previous;
        }
        else if (previous >= 0 && PreviousNonBlank(lines, previous) is >= 0 and int earlier
            && QuoteDetector.IsAttribution(lines[earlier] + " " + lines[previous]))
        {
            start = earlier;
        }

        return PreviousNonBlank(lines, start) < 0 ? -1 : start;
    }

    private static bool IsQuoted(string line) => line.TrimStart().StartsWith('>');

    private static int PreviousNonBlank(string[] lines, int index)
    {
        for (int i = index - 1; i >= 0; i--)
        {
            if (!string.IsNullOrWhiteSpace(lines[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>逐行加入文字（每行各自自動連結），行與行之間是換行；<paramref name="endWithNewline"/> 時最後一行也以換行結束。</summary>
    private static void AppendLines(IElement parent, ReadOnlySpan<string> lines, bool endWithNewline)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            AutoLinker.AppendLinked(parent, endWithNewline || i < lines.Length - 1 ? lines[i] + "\n" : lines[i]);
        }

        parent.Normalize();
    }
}
