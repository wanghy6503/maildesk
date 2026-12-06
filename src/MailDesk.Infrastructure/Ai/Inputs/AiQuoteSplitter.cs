using System.Text;
using System.Text.RegularExpressions;
using MailDesk.Infrastructure.Rendering;

namespace MailDesk.Infrastructure.Ai.Inputs;

/// <summary>
/// 把一封郵件的純文字分成它自己的新內容與末端的引文，規則與閱讀區摺疊引文相同（同一套各語言的詞彙）：只有末端的引文算引文，
/// 引文之後還有自己的內容（行內回覆）時那些引文留在新內容中；轉寄的內容是內容，不是引文；整封都是引文時不分開。
/// </summary>
/// <remarks>
/// 引文的開始是下列第一個出現的標記，或末端以 <c>&gt;</c> 開頭的行：歸屬行（「On … wrote:」這類，可以被換行成兩行）、
/// 「Original Message」的分隔行、寄件者標籤之後幾行內有日期、收件者、主旨中至少兩類的標頭區塊。
/// 緊接在引文之前的歸屬行與只有底線或連字號的分隔線一併算引文。轉寄的分隔行、或主旨帶轉寄前綴的標頭區塊之後不再找標記。
/// HTML 郵件的引文元素轉成文字之後沒有 <c>&gt;</c>，靠它之前的歸屬行或標頭區塊辨識；兩者都沒有時保留為新內容（寧可多送，不漏送）。
/// </remarks>
public static class AiQuoteSplitter
{
    // 標頭區塊：寄件者那一行之後這麼多行之內，要出現寄件日期、收件者、主旨中的至少兩類
    private const int HeaderWindow = 6;

    private static readonly Regex OriginalMessageSeparator = new(
        @"^-{2,}\s*(?:" + string.Join('|', QuoteVocabulary.OriginalMessageSeparators.Select(Regex.Escape)) + @")\s*-{2,}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>分開新內容與末端的引文。</summary>
    /// <param name="text">郵件的純文字（閱讀的文字服務提供的原文）。</param>
    /// <returns>新內容（去掉結尾的空白）與引文（沒有末端的引文時為 <see langword="null"/>）。</returns>
    public static (string Body, string? Quote) Split(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (string.Empty, null);
        }

        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        string[] clean = [.. lines.Select(Clean)];
        bool[] quoted = new bool[lines.Length];
        int marker = lines.Length;
        for (int i = 0; i < lines.Length; i++)
        {
            if (clean[i].StartsWith('>'))
            {
                quoted[i] = true;
                continue;
            }

            if (IsForwardSeparator(clean[i]) || (IsHeaderBlock(clean, i) && ForwardedSubject(clean, i)))
            {
                // 之後是轉寄的內容
                break;
            }

            if (OriginalMessageSeparator.IsMatch(clean[i]) || IsHeaderBlock(clean, i) || IsAttributionAt(clean, i))
            {
                marker = i;
                break;
            }
        }

        for (int i = marker; i < lines.Length; i++)
        {
            quoted[i] = true;
        }

        int lastPlain = LastContent(clean, quoted, lines.Length);
        if (lastPlain < 0)
        {
            return (text.Trim(), null);
        }

        int start = -1;
        for (int i = lastPlain + 1; i < lines.Length; i++)
        {
            if (clean[i].Length > 0)
            {
                start = i;
                break;
            }
        }

        if (start < 0)
        {
            return (text.Trim(), null);
        }

        // 緊接在引文之前的歸屬行（含被換行成兩行的）或分隔線也是引文
        int previous = LastContent(clean, quoted, lastPlain);
        if (QuoteDetector.IsAttribution(clean[lastPlain]) || IsRule(clean[lastPlain]))
        {
            start = lastPlain;
        }
        else if (previous >= 0 && QuoteDetector.IsAttribution(clean[previous] + " " + clean[lastPlain]))
        {
            start = previous;
        }

        string body = string.Join('\n', lines[..start]).TrimEnd();
        if (body.Trim().Length == 0)
        {
            return (text.Trim(), null);
        }

        return (body, string.Join('\n', lines[start..]).Trim());
    }

    /// <summary>在 <paramref name="end"/> 之前最後一個不是引文、不是空白的行；沒有時為 -1。</summary>
    private static int LastContent(string[] clean, bool[] quoted, int end)
    {
        for (int i = end - 1; i >= 0; i--)
        {
            if (!quoted[i] && clean[i].Length > 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsAttributionAt(string[] clean, int line) =>
        QuoteDetector.IsAttribution(clean[line])
        || (line + 1 < clean.Length && clean[line].Length > 0 && QuoteDetector.IsAttribution(clean[line] + " " + clean[line + 1]));

    private static bool IsForwardSeparator(string text) =>
        QuoteVocabulary.ForwardPhrases.Any(phrase => text.Contains(phrase, StringComparison.OrdinalIgnoreCase))
        && (text.Contains("--", StringComparison.Ordinal) || text.EndsWith(':') || text.EndsWith('\uFF1A'));

    private static bool IsHeaderBlock(string[] clean, int line)
    {
        if (LabelValue(clean[line], QuoteVocabulary.FromLabels) is null)
        {
            return false;
        }

        bool date = false, to = false, subject = false;
        for (int next = line + 1; next <= line + HeaderWindow && next < clean.Length; next++)
        {
            date |= LabelValue(clean[next], QuoteVocabulary.DateLabels) is not null;
            to |= LabelValue(clean[next], QuoteVocabulary.ToLabels) is not null;
            subject |= LabelValue(clean[next], QuoteVocabulary.SubjectLabels) is not null;
        }

        return (date ? 1 : 0) + (to ? 1 : 0) + (subject ? 1 : 0) >= 2;
    }

    private static bool ForwardedSubject(string[] clean, int headerLine)
    {
        for (int next = headerLine + 1; next <= headerLine + HeaderWindow && next < clean.Length; next++)
        {
            if (LabelValue(clean[next], QuoteVocabulary.SubjectLabels) is { } subject)
            {
                return QuoteVocabulary.ForwardSubjectPrefixes.Any(prefix => LabelValue(subject, [prefix]) is not null);
            }
        }

        return false;
    }

    /// <summary>一行以標籤加冒號（全形或半形）開始時，冒號之後的文字；否則為 <see langword="null"/>。</summary>
    private static string? LabelValue(string text, string[] labels)
    {
        foreach (string label in labels)
        {
            if (text.Length > label.Length && text.StartsWith(label, StringComparison.OrdinalIgnoreCase))
            {
                ReadOnlySpan<char> rest = text.AsSpan(label.Length).TrimStart();
                if (rest.Length > 0 && rest[0] is ':' or '\uFF1A')
                {
                    return rest[1..].Trim().ToString();
                }
            }
        }

        return null;
    }

    /// <summary>只有底線或連字號（至少 5 個）的分隔線，例如 Outlook 在引文的標頭區塊之前的那一行。</summary>
    private static bool IsRule(string text) => text.Length >= 5 && text.All(c => c is '_' or '-');

    /// <summary>連續的空白（含不換行空白）合成一個空格並去掉前後的空白。</summary>
    private static string Clean(string line)
    {
        var builder = new StringBuilder(line.Length);
        bool pendingSpace = false;
        foreach (char c in line)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }
}
