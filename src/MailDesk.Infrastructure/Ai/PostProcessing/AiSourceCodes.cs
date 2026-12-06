using System.Globalization;
using System.Text.RegularExpressions;
using MailDesk.Core.Ai.Reading;

namespace MailDesk.Infrastructure.Ai.PostProcessing;

/// <summary>
/// 來源代號的驗證：模型引用的每個代號必須是這次輸入中的代號（<c>m1</c>、<c>m2</c>…；分段的 <c>m1#2</c> 視為 <c>m1</c>），
/// 才對回郵件識別碼；其他的代號被移除並標示「來源無效」，沒有任何有效來源的項目標示「沒有來源」。
/// </summary>
public static partial class AiSourceCodes
{
    /// <summary>
    /// 代號的正規形式：去掉前後的空白、引號與括號，不分大小寫，分段的後綴去掉（<c>[M1#2]</c> 成為 <c>m1</c>）；不是代號的形式時為 <see langword="null"/>。
    /// </summary>
    public static string? Normalize(string? code)
    {
        Match match = Code().Match(AiTextMatch.Unwrap(code).ToLowerInvariant());
        return match.Success ? "m" + int.Parse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// 把模型列出的代號對回郵件：有效的依列出的順序、不重複；有任何無效的代號時標示 <see cref="AiItemMarks.InvalidSourceRemoved"/>，
    /// 沒有任何有效的代號時標示 <see cref="AiItemMarks.NoSource"/>。
    /// </summary>
    /// <param name="codes">模型列出的代號；<see langword="null"/> 視為沒有。</param>
    /// <param name="sources">這次輸入的來源。</param>
    public static (IReadOnlyList<AiCitation> Citations, AiItemMarks Marks) Resolve(IEnumerable<string?>? codes, IReadOnlyList<AiReadingSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var citations = new List<AiCitation>();
        AiItemMarks marks = AiItemMarks.None;
        foreach (string? raw in codes ?? [])
        {
            string? code = Normalize(raw);
            AiReadingSource? source = code is null ? null : sources.FirstOrDefault(s => s.Code == code);
            if (source is null)
            {
                marks |= AiItemMarks.InvalidSourceRemoved;
            }
            else if (!citations.Any(c => c.Code == code))
            {
                citations.Add(new AiCitation(source.Code, source.Message));
            }
        }

        if (citations.Count == 0)
        {
            marks |= AiItemMarks.NoSource;
        }

        return (citations, marks);
    }

    /// <summary>
    /// 自由文字中以方括號引用的代號（<c>[m2]</c>、<c>[m1, m3]</c>、<c>[m1#2]</c>），依出現的順序、不重複；
    /// 有效的對回郵件，其他的列為無效。
    /// </summary>
    public static (IReadOnlyList<AiCitation> Citations, IReadOnlyList<string> Invalid) FromText(string text, IReadOnlyList<AiReadingSource> sources)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(sources);
        var citations = new List<AiCitation>();
        var invalid = new List<string>();
        foreach (Match group in BracketedCodes().Matches(text))
        {
            foreach (Match item in CodeInText().Matches(group.Value))
            {
                string code = Normalize(item.Value)!;
                if (sources.FirstOrDefault(s => s.Code == code) is { } source)
                {
                    if (!citations.Any(c => c.Code == code))
                    {
                        citations.Add(new AiCitation(source.Code, source.Message));
                    }
                }
                else if (!invalid.Contains(code))
                {
                    invalid.Add(code);
                }
            }
        }

        return (citations, invalid);
    }

    [GeneratedRegex(@"^m(\d{1,6})(?:#\d{1,4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Code();

    [GeneratedRegex(@"\[\s*[mM]\d{1,6}(?:#\d{1,4})?(?:\s*[,\uFF0C\u3001;]\s*[mM]\d{1,6}(?:#\d{1,4})?)*\s*\]", RegexOptions.CultureInvariant)]
    private static partial Regex BracketedCodes();

    [GeneratedRegex(@"[mM]\d{1,6}(?:#\d{1,4})?", RegexOptions.CultureInvariant)]
    private static partial Regex CodeInText();
}
