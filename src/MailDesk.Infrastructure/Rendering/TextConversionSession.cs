using MailDesk.Core.Conversion;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 一封郵件的一次轉換：以同一個模式與保護詞轉換內文中的每一段文字，記下每段原文的結果（寫入衍生內容快取）、
/// 是否有任何文字被改變、是否有任何一段轉換失敗。已有衍生內容時先查它，查不到的才交給引擎。
/// </summary>
/// <remarks>
/// 轉換一律由原文進行：鍵是原文，結果不會再被拿來轉換。沒有中日韓文字的文字不會被改變，不交給引擎、也不記錄。
/// 只在一次產生之中依序使用，不會同時被多個執行緒呼叫。
/// </remarks>
internal sealed class TextConversionSession
{
    private readonly IChineseConverter _converter;
    private readonly ProtectedTermSet _terms;
    private readonly IReadOnlyDictionary<string, string>? _known;
    private readonly Dictionary<string, string> _results = new(StringComparer.Ordinal);

    /// <param name="converter">轉換引擎。</param>
    /// <param name="mode">模式；不得是不轉換。</param>
    /// <param name="terms">保護詞。</param>
    /// <param name="known">衍生內容快取中這封郵件的結果（原文對應到轉換後的文字）；沒有時為 <see langword="null"/>。</param>
    public TextConversionSession(IChineseConverter converter, ChineseConversionMode mode, ProtectedTermSet terms, IReadOnlyDictionary<string, string>? known)
    {
        _converter = converter;
        Mode = mode;
        _terms = terms;
        _known = known;
    }

    public ChineseConversionMode Mode { get; }

    /// <summary>至少有一段文字被改變。</summary>
    public bool Changed { get; private set; }

    /// <summary>至少有一段文字轉換失敗（那段顯示原文）；這時結果不寫入任何快取。</summary>
    public bool Failed { get; private set; }

    /// <summary>至少有一段文字不在衍生內容中，由引擎轉換。</summary>
    public bool ConvertedByEngine { get; private set; }

    /// <summary>這次遇到的每段需要轉換的原文與它的結果（未改變的文字對應到自己）。</summary>
    public IReadOnlyDictionary<string, string> Results => _results;

    /// <summary>轉換一段原文；不需要轉換或轉換失敗時傳回原文。</summary>
    public string Convert(string original)
    {
        if (original.Length == 0 || !ChineseText.MayNeedConversion(original))
        {
            return original;
        }

        if (!_results.TryGetValue(original, out string? converted))
        {
            if (_known is not null && _known.TryGetValue(original, out string? cached))
            {
                converted = cached;
            }
            else
            {
                ChineseConversionResult result = _converter.ConvertProtected(original, Mode, _terms);
                if (!result.Converted)
                {
                    Failed = true;
                    return original;
                }

                ConvertedByEngine = true;
                converted = result.Text;
            }

            _results[original] = converted;
        }

        if (!string.Equals(converted, original, StringComparison.Ordinal))
        {
            Changed = true;
        }

        return converted;
    }
}
