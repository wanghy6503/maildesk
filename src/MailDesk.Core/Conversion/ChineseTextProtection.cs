using System.Text;

namespace MailDesk.Core.Conversion;

/// <summary>文字的一段：保護段原樣保留，可轉換段交給轉換引擎。</summary>
/// <param name="Start">在原文中的起點（UTF-16 索引）。</param>
/// <param name="Length">長度，至少 1。</param>
/// <param name="IsProtected">是保護段。</param>
public readonly record struct TextSegment(int Start, int Length, bool IsProtected);

/// <summary>
/// 純文字層的轉換保護：清單的主旨與摘要、純文字閱讀與搜尋的正規化共用的規則。HTML 的元素與屬性規則不在這裡，
/// 由內文的管線在呼叫這裡之前處理。
/// </summary>
/// <remarks>
/// 不轉換的內容：
/// <list type="bullet">
/// <item>網址與電子郵件位址，辨識規則與閱讀區的自動連結相同（<see cref="TextLinkDetector"/>）；</item>
/// <item>檔案路徑（Windows 的磁碟與 UNC 路徑、Unix 路徑；含空白的路徑只辨識到空白之前）；</item>
/// <item>含日文假名的段落：以空行分段，段落中只要有一個假名，整段都不轉換（日文的漢字經簡繁轉換會被改寫）；
/// 沒有空行的文字（例如主旨）整段是一個段落；</item>
/// <item>保護詞：以原文比對，由左而右、同一個位置取最長的保護詞。</item>
/// </list>
/// 文字先切成保護段與可轉換段，每個可轉換段分別轉換後依原順序接回；跨越保護段邊界的詞彙因此不會被整體轉換，這是刻意的取捨。
/// </remarks>
public static class ChineseTextProtection
{
    /// <summary>把 <paramref name="text"/> 切成依序相連、涵蓋全文的保護段與可轉換段（相鄰的同類段已合併）；空字串傳回空清單。</summary>
    public static IReadOnlyList<TextSegment> Split(string text, ProtectedTermSet terms)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(terms);
        if (text.Length == 0)
        {
            return [];
        }

        var ranges = new List<(int Start, int End)>();
        AddKanaParagraphs(text, ranges);
        ranges.AddRange(TextLinkDetector.Find(text).Select(link => (link.Start, link.Start + link.Length)));
        ranges.AddRange(FilePathDetector.Find(text).Select(path => (path.Start, path.Start + path.Length)));
        AddTerms(text, terms, ranges);
        ranges.Sort();

        var segments = new List<TextSegment>();
        int position = 0;
        foreach ((int start, int end) in ranges)
        {
            if (end <= position)
            {
                continue;
            }

            if (start > position)
            {
                segments.Add(new TextSegment(position, start - position, IsProtected: false));
                position = start;
            }

            if (segments.Count > 0 && segments[^1].IsProtected && segments[^1].Start + segments[^1].Length == position)
            {
                TextSegment last = segments[^1];
                segments[^1] = last with { Length = end - last.Start };
            }
            else
            {
                segments.Add(new TextSegment(position, end - position, IsProtected: true));
            }

            position = end;
        }

        if (position < text.Length)
        {
            segments.Add(new TextSegment(position, text.Length - position, IsProtected: false));
        }

        return segments;
    }

    /// <summary>
    /// 套用保護規則後以 <paramref name="mode"/> 轉換：只轉換可轉換段，保護段原樣保留，再依原順序接回。
    /// </summary>
    /// <returns>
    /// 所有可轉換段都轉換成功時是接回的文字與 <see cref="ChineseConversionResult.Converted"/> 為 <see langword="true"/>
    /// （整段都是保護段時是原文與 <see langword="true"/>）；不轉換、引擎無法使用或任何一段轉換失敗時是原文與 <see langword="false"/>。
    /// </returns>
    /// <remarks>與 <see cref="IChineseConverter.Convert"/> 相同：第一次使用時可能等待引擎載入，不要在介面執行緒上呼叫。</remarks>
    public static ChineseConversionResult ConvertProtected(
        this IChineseConverter converter, string text, ChineseConversionMode mode, ProtectedTermSet terms)
    {
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(terms);
        if (mode == ChineseConversionMode.Off)
        {
            return new ChineseConversionResult(text, Converted: false);
        }

        IReadOnlyList<TextSegment> segments = Split(text, terms);
        if (!segments.Any(segment => segment.IsProtected))
        {
            return converter.Convert(text, mode);
        }

        var builder = new StringBuilder(text.Length);
        foreach (TextSegment segment in segments)
        {
            string part = text.Substring(segment.Start, segment.Length);
            if (segment.IsProtected)
            {
                builder.Append(part);
                continue;
            }

            ChineseConversionResult converted = converter.Convert(part, mode);
            if (!converted.Converted)
            {
                return new ChineseConversionResult(text, Converted: false);
            }

            builder.Append(converted.Text);
        }

        return new ChineseConversionResult(builder.ToString(), Converted: true);
    }

    /// <summary>
    /// 文字含日文假名（平假名、片假名、片假名擴充、半形片假名與假名補充區；不含片假名的中點「・」，它也出現在中文的譯名中）。
    /// </summary>
    public static bool ContainsKana(ReadOnlySpan<char> text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value is (>= 0x3041 and <= 0x309F)
                or (>= 0x30A1 and <= 0x30FA)
                or (>= 0x30FC and <= 0x30FF)
                or (>= 0x31F0 and <= 0x31FF)
                or (>= 0xFF66 and <= 0xFF9F)
                or (>= 0x1B000 and <= 0x1B16F))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>含假名的段落整段列為保護。段落以空行（只有空白的行）分隔。</summary>
    private static void AddKanaParagraphs(string text, List<(int Start, int End)> ranges)
    {
        int paragraphStart = -1;
        int paragraphEnd = 0;
        int lineStart = 0;
        while (lineStart <= text.Length)
        {
            int newline = text.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? text.Length : newline;
            bool blank = text.AsSpan(lineStart, lineEnd - lineStart).IsWhiteSpace();
            if (blank)
            {
                AddIfKana(text, paragraphStart, paragraphEnd, ranges);
                paragraphStart = -1;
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

        AddIfKana(text, paragraphStart, paragraphEnd, ranges);
    }

    private static void AddIfKana(string text, int start, int end, List<(int Start, int End)> ranges)
    {
        if (start >= 0 && ContainsKana(text.AsSpan(start, end - start)))
        {
            ranges.Add((start, end));
        }
    }

    private static void AddTerms(string text, ProtectedTermSet terms, List<(int Start, int End)> ranges)
    {
        if (terms.Count == 0)
        {
            return;
        }

        for (int index = 0; index < text.Length;)
        {
            int length = terms.LongestMatchAt(text, index);
            if (length > 0)
            {
                ranges.Add((index, index + length));
                index += length;
            }
            else
            {
                index++;
            }
        }
    }
}
