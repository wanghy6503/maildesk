using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 在文字區塊或行內的 <see cref="Span"/> 中以強調樣式標示符合的文字（搜尋結果的主旨與摘要）。
/// 以 <see cref="TextProperty"/> 取代元素原本的文字；<see cref="TermsProperty"/> 是要標示的詞，空白時只顯示文字。
/// </summary>
/// <remarks>
/// 比對以與全文索引相同的正規化進行：逐個字元群做 NFKC 正規化並轉為小寫，所以全形與半形、大小寫都視為相同；
/// 標示的範圍對回原本的文字，顯示的仍是原文。重疊的命中合併為一段。標示的樣式是淡色的警示底與粗體，
/// 高對比主題中底色與一般底色相同時仍以粗體區分。
/// </remarks>
public static class TextHighlight
{
    /// <summary>要顯示的文字。</summary>
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(TextHighlight), new PropertyMetadata(null, OnChanged));

    /// <summary>要標示的詞；空白或沒有時不標示。</summary>
    public static readonly DependencyProperty TermsProperty = DependencyProperty.RegisterAttached(
        "Terms", typeof(IReadOnlyList<string>), typeof(TextHighlight), new PropertyMetadata(null, OnChanged));

    /// <summary>標示的底色的資源鍵。</summary>
    public const string MatchBackgroundKey = "Md.Brush.Status.Warning.Surface";

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    public static IReadOnlyList<string>? GetTerms(DependencyObject element) => (IReadOnlyList<string>?)element.GetValue(TermsProperty);

    public static void SetTerms(DependencyObject element, IReadOnlyList<string>? value) => element.SetValue(TermsProperty, value);

    /// <summary>
    /// 文字中符合任何一個詞的範圍（原文的 UTF-16 位置與長度），依位置排列、互不重疊。
    /// 比對不分全形半形與大小寫；空白的詞略過。
    /// </summary>
    public static IReadOnlyList<(int Start, int Length)> FindMatches(string text, IEnumerable<string>? terms)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<string> needles = [.. (terms ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => Normalize(t.Trim())).Where(t => t.Length > 0)];
        if (text.Length == 0 || needles.Count == 0)
        {
            return [];
        }

        // 逐個字元群正規化，記住正規化後每個字元來自原文的哪一個字元群，命中才能對回原文
        var normalized = new StringBuilder(text.Length);
        List<(int Start, int End)> origin = [];
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            int start = elements.ElementIndex;
            string element = (string)elements.Current;
            string folded = Normalize(element);
            foreach (char _ in folded)
            {
                origin.Add((start, start + element.Length));
            }

            normalized.Append(folded);
        }

        string haystack = normalized.ToString();
        List<(int Start, int End)> hits = [];
        foreach (string needle in needles)
        {
            for (int index = haystack.IndexOf(needle, StringComparison.Ordinal); index >= 0; index = haystack.IndexOf(needle, index + 1, StringComparison.Ordinal))
            {
                hits.Add((origin[index].Start, origin[index + needle.Length - 1].End));
            }
        }

        List<(int Start, int Length)> merged = [];
        foreach ((int start, int end) in hits.OrderBy(h => h.Start).ThenByDescending(h => h.End))
        {
            if (merged.Count > 0 && start <= merged[^1].Start + merged[^1].Length)
            {
                (int lastStart, int lastLength) = merged[^1];
                merged[^1] = (lastStart, Math.Max(lastStart + lastLength, end) - lastStart);
            }
            else
            {
                merged.Add((start, end - start));
            }
        }

        return merged;
    }

    private static string Normalize(string text) =>
        (text.IsNormalized(NormalizationForm.FormKC) ? text : text.Normalize(NormalizationForm.FormKC)).ToLowerInvariant();

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        InlineCollection? inlines = d switch
        {
            TextBlock block => block.Inlines,
            Span span => span.Inlines,
            _ => null,
        };
        if (inlines is null)
        {
            return;
        }

        string text = GetText(d) ?? string.Empty;
        IReadOnlyList<(int Start, int Length)> matches = FindMatches(text, GetTerms(d));
        inlines.Clear();
        if (matches.Count == 0)
        {
            if (text.Length > 0)
            {
                inlines.Add(new Run(text));
            }

            return;
        }

        int position = 0;
        foreach ((int start, int length) in matches)
        {
            if (start > position)
            {
                inlines.Add(new Run(text[position..start]));
            }

            var match = new Run(text.Substring(start, length)) { FontWeight = FontWeights.SemiBold };
            match.SetResourceReference(TextElement.BackgroundProperty, MatchBackgroundKey);
            inlines.Add(match);
            position = start + length;
        }

        if (position < text.Length)
        {
            inlines.Add(new Run(text[position..]));
        }
    }
}
