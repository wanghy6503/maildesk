using System.Text;

namespace MailDesk.Core.Search;

/// <summary>
/// 查詢語言的解析器：把查詢文字解析為語法樹，修正可以修正的語法錯誤並回報每一處修正，再檢查結構化詞項的值。
/// 只依輸入計算，不讀取任何資料；位置的值以注入的 <see cref="ISearchLocationResolver"/> 檢查。
/// </summary>
/// <remarks>
/// <para>
/// 以空白分隔的詞項是 AND。優先序由高到低是括號、否定（前置的 <c>-</c> 或 <c>NOT</c>，作用在緊接的一個詞項或括號）、
/// AND（明寫或空白）、OR；<c>AND</c>、<c>OR</c>、<c>NOT</c> 只有全大寫時是運算子。
/// 單獨的 <c>-</c>（後面是空白、右括號或結尾）是文字。
/// </para>
/// <para>
/// 詞是到空白或括號為止的文字；以雙引號開頭的是片語，延伸到下一個沒有跳脫的雙引號，片語中 <c>\"</c> 是雙引號、
/// <c>\\</c> 是反斜線，其他反斜線照原樣保留。英文字母開頭、由字母與底線組成的名稱接著冒號是欄位；
/// 未知的名稱之後是 <c>//</c> 時是網址，只是一般的詞。欄位名稱不分大小寫，值是緊接的詞、片語或括號群組。群組 <c>field:(a OR -b)</c> 展開為 <c>field:a OR -field:b</c>，
/// 群組中明寫的其他欄位以它自己的欄位為準。
/// </para>
/// <para>
/// 可以修正的錯誤不放棄查詢（<see cref="SearchCorrectionKind"/>）。結構化詞項的值不合法、或位置對不到任何集合時，
/// 那個詞項無效（<see cref="SearchParseResult.Errors"/>），整個查詢不應執行，不退回把整串文字當作全文搜尋。
/// </para>
/// </remarks>
public static class SearchQueryParser
{
    /// <summary>解析查詢文字。</summary>
    /// <param name="text">查詢文字。</param>
    /// <param name="locations">檢查 <c>in:</c>、<c>label:</c> 的值；為 <see langword="null"/> 時不檢查位置。</param>
    public static SearchParseResult Parse(string text, ISearchLocationResolver? locations = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parser = new Parser(text);
        SearchNode? query = parser.ParseQuery();
        List<SearchTermError> errors = [];
        foreach ((SearchTerm term, int position, int length) in parser.Terms)
        {
            if (Check(term, locations) is { } reason)
            {
                errors.Add(new SearchTermError(term, reason, position, length));
            }
        }

        return new SearchParseResult(query, [.. parser.Corrections.OrderBy(c => c.Position)], errors);
    }

    /// <summary><c>is:</c> 接受的值。</summary>
    internal static readonly string[] States = ["unread", "read", "starred", "unstarred", "draft"];

    private static SearchErrorReason? Check(SearchTerm term, ISearchLocationResolver? locations) => term.Field switch
    {
        SearchField.After or SearchField.Before when !SearchValues.TryParseDate(term.Value, out _) => SearchErrorReason.InvalidDate,
        SearchField.NewerThan or SearchField.OlderThan when !SearchValues.TryParseRelativeTime(term.Value, out _) => SearchErrorReason.InvalidRelativeTime,
        SearchField.Larger or SearchField.Smaller when !SearchValues.TryParseSize(term.Value, out _) => SearchErrorReason.InvalidSize,
        SearchField.Is when !States.Contains(term.Value, StringComparer.Ordinal) => SearchErrorReason.UnsupportedValue,
        SearchField.Has when term.Value != "attachment" => SearchErrorReason.UnsupportedValue,
        SearchField.Location when locations is not null && locations.Resolve(term.Value).Count == 0 => SearchErrorReason.UnknownLocation,
        _ => null,
    };

    /// <summary>遞迴下降的解析器；每個方法從目前位置開始，結束時位置在它讀過的文字之後。</summary>
    private sealed class Parser(string text)
    {
        private int _position;

        public List<SearchCorrection> Corrections { get; } = [];

        /// <summary>建立過的每個詞項與它在查詢文字中的範圍；建立的詞項一定在語法樹中。</summary>
        public List<(SearchTerm Term, int Position, int Length)> Terms { get; } = [];

        private bool AtEnd => _position >= text.Length;

        private char Current => text[_position];

        /// <summary>整個查詢：不成對的右括號忽略之後，前後兩段以 AND 連接。</summary>
        public SearchNode? ParseQuery()
        {
            var parts = new List<SearchNode>();
            while (true)
            {
                if (ParseOr(field: null) is { } node)
                {
                    parts.Add(node);
                }

                SkipWhitespace();
                if (AtEnd)
                {
                    break;
                }

                // 最上層的 OR 只在結尾或右括號停下，所以這裡是不成對的右括號
                Correct(SearchCorrectionKind.UnmatchedClosingParenthesis, _position, 1);
                _position++;
            }

            return SearchAnd.Combine(parts);
        }

        private SearchNode? ParseOr(SearchField? field)
        {
            var operands = new List<SearchNode>();
            int? pendingOr = null;
            while (true)
            {
                SkipWhitespace();
                if (AtEnd || Current == ')')
                {
                    break;
                }

                if (IsKeyword("OR"))
                {
                    // 前面沒有運算元，或連續兩個 OR：這一個沒有左邊的運算元
                    if (operands.Count == 0 || pendingOr is not null)
                    {
                        Correct(SearchCorrectionKind.DanglingOperator, _position, 2);
                    }
                    else
                    {
                        pendingOr = _position;
                    }

                    _position += 2;
                    continue;
                }

                if (ParseAnd(field) is { } operand)
                {
                    operands.Add(operand);
                    pendingOr = null;
                }
            }

            if (pendingOr is { } dangling)
            {
                Correct(SearchCorrectionKind.DanglingOperator, dangling, 2);
            }

            return SearchOr.Combine(operands);
        }

        private SearchNode? ParseAnd(SearchField? field)
        {
            var operands = new List<SearchNode>();
            while (true)
            {
                SkipWhitespace();
                if (AtEnd || Current == ')' || IsKeyword("OR"))
                {
                    break;
                }

                if (IsKeyword("AND"))
                {
                    int start = _position;
                    _position += 3;
                    SkipWhitespace();
                    if (operands.Count == 0 || AtEnd || Current == ')' || IsKeyword("OR") || IsKeyword("AND"))
                    {
                        Correct(SearchCorrectionKind.DanglingOperator, start, 3);
                    }

                    continue;
                }

                if (ParseUnary(field) is { } operand)
                {
                    operands.Add(operand);
                }
            }

            return SearchAnd.Combine(operands);
        }

        private SearchNode? ParseUnary(SearchField? field)
        {
            if (IsKeyword("NOT"))
            {
                int start = _position;
                _position += 3;
                SkipWhitespace();
                if (AtEnd || Current == ')' || IsKeyword("OR") || IsKeyword("AND"))
                {
                    Correct(SearchCorrectionKind.DanglingOperator, start, 3);
                    return null;
                }

                return Negate(ParseUnary(field));
            }

            if (Current == '-' && _position + 1 < text.Length && !char.IsWhiteSpace(text[_position + 1]) && text[_position + 1] != ')')
            {
                _position++;

                // 緊接在 - 之後的 AND、OR、NOT 是文字；再一個 - 是另一層否定
                return Negate(Current == '-' ? ParseUnary(field) : ParsePrimary(field));
            }

            return ParsePrimary(field);
        }

        private static SearchNot? Negate(SearchNode? operand) => operand is null ? null : new SearchNot(operand);

        private SearchNode? ParsePrimary(SearchField? field) => Current == '(' ? ParseGroup(field) : ParseTerm(field);

        /// <summary>括號群組；在欄位之後時，群組中沒有明寫欄位的詞項都屬於那個欄位。</summary>
        private SearchNode? ParseGroup(SearchField? field)
        {
            int start = _position;
            _position++;
            SearchNode? node = ParseOr(field);
            SkipWhitespace();
            if (!AtEnd && Current == ')')
            {
                _position++;
            }
            else
            {
                Correct(SearchCorrectionKind.UnclosedParenthesis, start, 1);
            }

            if (node is null)
            {
                Correct(SearchCorrectionKind.EmptyGroup, start, _position - start);
            }

            return node;
        }

        /// <summary>一個詞、片語或「欄位:值」；欄位之後是括號時是那個欄位的群組，結果可能是 AND、OR 或否定。</summary>
        private SearchNode? ParseTerm(SearchField? field)
        {
            int start = _position;
            SearchField context = field ?? SearchField.Text;
            if (Current == '"')
            {
                return MakeTerm(context, ReadQuoted(), isPhrase: true, start);
            }

            FieldSyntax syntax = SearchQueryFormatter.Field(text, _position, out int nameLength, out SearchField known);
            if (syntax == FieldSyntax.Known)
            {
                _position += nameLength + 1;
                if (AtEnd || char.IsWhiteSpace(Current) || Current == ')')
                {
                    Correct(SearchCorrectionKind.MissingValue, start, _position - start);
                    return null;
                }

                if (Current == '(')
                {
                    return ParseGroup(known);
                }

                return Current == '"'
                    ? MakeTerm(known, ReadQuoted(), isPhrase: true, start)
                    : MakeTerm(known, ReadWord(), isPhrase: false, start);
            }

            if (syntax == FieldSyntax.Unknown)
            {
                // 未知的欄位：整個詞（含冒號之後的值）當作目前欄位的文字片語
                string name = text.Substring(_position, nameLength);
                _position += nameLength + 1;
                Correct(SearchCorrectionKind.UnknownField, start, nameLength);
                string rest = !AtEnd && Current == '"' ? ReadQuoted() : ReadWord();
                return MakeTerm(context, name + ":" + rest, isPhrase: true, start);
            }

            string word = ReadWord();
            return MakeTerm(context, word, isPhrase: !SearchQueryFormatter.CanWriteBare(context, word), start);
        }

        /// <summary>
        /// 建立詞項並記錄它的範圍。空白的值不成為詞項（記錄修正）；不能不加引號寫回的值一律是片語。
        /// </summary>
        private SearchTerm? MakeTerm(SearchField field, string value, bool isPhrase, int start)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                Correct(field == SearchField.Text ? SearchCorrectionKind.EmptyPhrase : SearchCorrectionKind.MissingValue, start, _position - start);
                return null;
            }

            // 狀態的值由詞項正規化為小寫，正規化之後才判斷能不能不加引號
            string canonical = field is SearchField.Is or SearchField.Has ? value.Trim().ToLowerInvariant() : value;
            var term = new SearchTerm(field, value, isPhrase || !SearchQueryFormatter.CanWriteBare(field, canonical));
            Terms.Add((term, start, _position - start));
            return term;
        }

        /// <summary>從雙引號開始讀一個片語，傳回去掉引號與跳脫之後的值；沒有結尾的引號時延伸到結尾並記錄修正。</summary>
        private string ReadQuoted()
        {
            int start = _position;
            _position++;
            var value = new StringBuilder();
            while (!AtEnd)
            {
                char c = Current;
                if (c == '\\' && _position + 1 < text.Length && text[_position + 1] is '"' or '\\')
                {
                    value.Append(text[_position + 1]);
                    _position += 2;
                    continue;
                }

                _position++;
                if (c == '"')
                {
                    return value.ToString();
                }

                value.Append(c);
            }

            Correct(SearchCorrectionKind.UnclosedQuote, start, 1);
            return value.ToString();
        }

        /// <summary>讀到空白、括號或結尾為止的文字。</summary>
        private string ReadWord()
        {
            int start = _position;
            while (!AtEnd && !char.IsWhiteSpace(Current) && Current is not ('(' or ')'))
            {
                _position++;
            }

            return text[start.._position];
        }

        /// <summary>目前位置是全大寫的運算子，而且後面是空白、括號或結尾。</summary>
        private bool IsKeyword(string keyword)
        {
            if (!text.AsSpan(_position).StartsWith(keyword, StringComparison.Ordinal))
            {
                return false;
            }

            int end = _position + keyword.Length;
            return end >= text.Length || char.IsWhiteSpace(text[end]) || text[end] is '(' or ')';
        }

        private void SkipWhitespace()
        {
            while (!AtEnd && char.IsWhiteSpace(Current))
            {
                _position++;
            }
        }

        private void Correct(SearchCorrectionKind kind, int position, int length) =>
            Corrections.Add(new SearchCorrection(kind, position, length, text.Substring(position, length)));
    }
}
