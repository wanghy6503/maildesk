namespace MailDesk.Core.Search;

/// <summary>解析器自動修正的語法錯誤種類；修正之後查詢照常執行，介面說明做了哪些修正。</summary>
public enum SearchCorrectionKind
{
    /// <summary>不成對的雙引號：片語延伸到查詢的結尾。</summary>
    UnclosedQuote,

    /// <summary>不成對的左括號：在查詢的結尾補上右括號。</summary>
    UnclosedParenthesis,

    /// <summary>不成對的右括號：忽略。</summary>
    UnmatchedClosingParenthesis,

    /// <summary>未知的欄位名稱（例如 <c>foo:bar</c>）：整個詞當作文字片語。</summary>
    UnknownField,

    /// <summary>欄位之後沒有值（例如結尾的 <c>from:</c>）：忽略這個欄位。</summary>
    MissingValue,

    /// <summary>空的片語（<c>""</c>）：忽略。</summary>
    EmptyPhrase,

    /// <summary>空的括號（<c>()</c>）：忽略。</summary>
    EmptyGroup,

    /// <summary>缺少運算元的 <c>AND</c>、<c>OR</c> 或 <c>NOT</c>（例如結尾的 <c>OR</c>）：忽略這個運算子。</summary>
    DanglingOperator,
}

/// <summary>解析器做的一處修正。</summary>
/// <param name="Kind">修正的種類。</param>
/// <param name="Position">被修正的文字在原本查詢文字中的位置（UTF-16 的索引）。</param>
/// <param name="Length">被修正的文字的長度。</param>
/// <param name="Text">被修正的文字，例如未知的欄位名稱或多餘的運算子。</param>
public sealed record SearchCorrection(SearchCorrectionKind Kind, int Position, int Length, string Text);

/// <summary>詞項的值無效的原因。</summary>
public enum SearchErrorReason
{
    /// <summary><c>after:</c>、<c>before:</c> 的值不是 <c>YYYY-MM-DD</c>、<c>YYYY/MM/DD</c>、<c>today</c> 或 <c>yesterday</c>，或不是存在的日期。</summary>
    InvalidDate,

    /// <summary><c>newer_than:</c>、<c>older_than:</c> 的值不是非負整數加 <c>d</c>、<c>w</c>、<c>m</c>、<c>y</c>。</summary>
    InvalidRelativeTime,

    /// <summary><c>larger:</c>、<c>smaller:</c> 的值不是非負整數（可加 <c>k</c>、<c>m</c>），或超出範圍。</summary>
    InvalidSize,

    /// <summary><c>in:</c>、<c>label:</c> 的值對不到任何資料夾、標籤或檢視。</summary>
    UnknownLocation,

    /// <summary><c>is:</c>、<c>has:</c> 的值不是支援的狀態。</summary>
    UnsupportedValue,
}

/// <summary>一個無效的詞項：有任何無效的詞項時整個查詢不執行。</summary>
/// <param name="Term">無效的詞項（語法樹中的那個節點）。</param>
/// <param name="Reason">原因。</param>
/// <param name="Position">詞項在原本查詢文字中的位置（UTF-16 的索引）。</param>
/// <param name="Length">詞項在原本查詢文字中的長度；欄位群組中的詞項只涵蓋群組中的那個值。</param>
public sealed record SearchTermError(SearchTerm Term, SearchErrorReason Reason, int Position, int Length);

/// <summary>解析的結果：語法樹、做過的修正與無效的詞項。</summary>
/// <param name="Query">語法樹；查詢文字修正後沒有任何詞項時為 <see langword="null"/>。有無效的詞項時仍是完整的語法樹。</param>
/// <param name="Corrections">做過的修正，依位置排列。</param>
/// <param name="Errors">無效的詞項，依位置排列；不是空的時查詢不執行。</param>
public sealed record SearchParseResult(SearchNode? Query, IReadOnlyList<SearchCorrection> Corrections, IReadOnlyList<SearchTermError> Errors)
{
    /// <summary>沒有無效的詞項，查詢可以執行。</summary>
    public bool IsValid => Errors.Count == 0;

    /// <summary>正規的查詢文字（<see cref="SearchNode.ToQueryText"/>）；沒有語法樹時是空字串。</summary>
    public string Text => Query?.ToQueryText() ?? string.Empty;

    public bool Equals(SearchParseResult? other) =>
        other is not null
        && Equals(Query, other.Query)
        && Corrections.SequenceEqual(other.Corrections)
        && Errors.SequenceEqual(other.Errors);

    public override int GetHashCode() => HashCode.Combine(Query, Corrections.Count, Errors.Count);
}
