using System.Text;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using MailDesk.Core.Conversion;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 純文字閱讀：內文的純文字以空行分段，每段整體轉換（跨越行內標籤的詞彙因此也能完整轉換），保留段落與換行。
/// 段落中不轉換的範圍（程式碼等）與文字層的保護（網址、位址、路徑、保護詞）仍然保留；含日文假名的段落整段不轉換。
/// </summary>
internal static class PlainTextReading
{
    /// <summary>以段落為單位轉換；<paramref name="session"/> 為 <see langword="null"/> 時傳回原文。</summary>
    public static string Convert(ExtractedText extracted, TextConversionSession? session)
    {
        string text = extracted.Text;
        if (session is null || text.Length == 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        int position = 0;
        foreach ((int start, int end) in Paragraphs(text))
        {
            builder.Append(text, position, start - position);
            AppendParagraph(builder, text, start, end, extracted.Protected, session);
            position = end;
        }

        builder.Append(text, position, text.Length - position);
        return builder.ToString();
    }

    /// <summary>純文字閱讀的框架內容：保留空白與換行並自動換行，自動連結網址與電子郵件位址；不摺疊引文。</summary>
    public static string Render(string text)
    {
        using IHtmlDocument document = MailHtml.Parser.ParseDocument(string.Empty);
        IElement container = document.CreateElement("div");
        container.ClassList.Add(PlainTextPipeline.PlainClass);
        container.SetAttribute("style", "white-space: pre-wrap; overflow-wrap: anywhere");
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            AutoLinker.AppendLinked(container, i < lines.Length - 1 ? lines[i] + "\n" : lines[i]);
        }

        container.Normalize();
        return container.ToHtml(MailHtml.Formatter);
    }

    /// <summary>段落：連續的非空白行（起點、終點），不含之間的空行。</summary>
    private static IEnumerable<(int Start, int End)> Paragraphs(string text)
    {
        int paragraphStart = -1;
        int paragraphEnd = 0;
        int lineStart = 0;
        while (lineStart <= text.Length)
        {
            int newline = text.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? text.Length : newline;
            if (text.AsSpan(lineStart, lineEnd - lineStart).IsWhiteSpace())
            {
                if (paragraphStart >= 0)
                {
                    yield return (paragraphStart, paragraphEnd);
                    paragraphStart = -1;
                }
            }
            else
            {
                if (paragraphStart < 0)
                {
                    paragraphStart = lineStart;
                }

                paragraphEnd = lineEnd;
            }

            if (newline < 0)
            {
                break;
            }

            lineStart = newline + 1;
        }

        if (paragraphStart >= 0)
        {
            yield return (paragraphStart, paragraphEnd);
        }
    }

    private static void AppendParagraph(
        StringBuilder builder,
        string text,
        int start,
        int end,
        IReadOnlyList<(int Start, int End)> protectedRanges,
        TextConversionSession session)
    {
        // 段落中只要有一個假名就整段不轉換（日文的漢字經簡繁轉換會被改寫）
        if (ChineseTextProtection.ContainsKana(text.AsSpan(start, end - start)))
        {
            builder.Append(text, start, end - start);
            return;
        }

        int position = start;
        foreach ((int rangeStart, int rangeEnd) in protectedRanges)
        {
            if (rangeEnd <= position || rangeStart >= end)
            {
                continue;
            }

            int from = Math.Max(rangeStart, position);
            int to = Math.Min(rangeEnd, end);
            if (from > position)
            {
                builder.Append(session.Convert(text[position..from]));
            }

            builder.Append(text, from, to - from);
            position = to;
        }

        if (position < end)
        {
            builder.Append(session.Convert(text[position..end]));
        }
    }
}
