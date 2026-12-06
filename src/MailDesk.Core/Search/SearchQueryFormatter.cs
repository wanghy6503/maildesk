using System.Text;

namespace MailDesk.Core.Search;

/// <summary>一個詞開頭的「名稱:」是什麼。</summary>
internal enum FieldSyntax
{
    /// <summary>不是欄位：沒有「名稱:」，或未知的名稱之後是網址的 <c>//</c>。</summary>
    None,

    /// <summary>已知的欄位。</summary>
    Known,

    /// <summary>未知的欄位名稱：整個詞當作文字。</summary>
    Unknown,
}

/// <summary>把語法樹寫回正規的查詢文字；與 <see cref="SearchQueryParser"/> 互為反向。</summary>
internal static class SearchQueryFormatter
{
    public static string Format(SearchNode node)
    {
        var builder = new StringBuilder();
        Write(builder, node);
        return builder.ToString();
    }

    /// <summary>
    /// 值能不加引號地寫回查詢文字，而且解析回來是同一個詞項：不含空白與括號、不以雙引號開頭。
    /// 文字詞項另外不能以 <c>-</c> 開頭（會變成否定；單獨的 <c>-</c> 除外）、不能是運算子，也不能看起來像欄位。
    /// </summary>
    public static bool CanWriteBare(SearchField field, string value)
    {
        if (value.Length == 0 || value[0] == '"')
        {
            return false;
        }

        foreach (char c in value)
        {
            if (char.IsWhiteSpace(c) || c is '(' or ')')
            {
                return false;
            }
        }

        if (field != SearchField.Text)
        {
            return true;
        }

        if (value is "AND" or "OR" or "NOT" || (value[0] == '-' && value.Length > 1))
        {
            return false;
        }

        return Field(value, 0, out _, out _) == FieldSyntax.None;
    }

    /// <summary>
    /// 從 <paramref name="start"/> 開始是不是「名稱:」：英文字母開頭、由字母與底線組成的名稱接著冒號。
    /// 已知的欄位名稱一律是欄位；未知的名稱是要當作文字的未知欄位，但冒號之後是 <c>//</c> 時是網址，只是一般的詞。
    /// 解析器與 <see cref="CanWriteBare"/> 以同一個規則判斷。
    /// </summary>
    /// <param name="text">文字。</param>
    /// <param name="start">開始的位置。</param>
    /// <param name="nameLength">名稱的長度（不含冒號）；不是「名稱:」時為 0。</param>
    /// <param name="field">已知的欄位；其他情形是 <see cref="SearchField.Text"/>。</param>
    public static FieldSyntax Field(string text, int start, out int nameLength, out SearchField field)
    {
        nameLength = 0;
        field = SearchField.Text;
        if (start >= text.Length || !char.IsAsciiLetter(text[start]))
        {
            return FieldSyntax.None;
        }

        int end = start + 1;
        while (end < text.Length && (char.IsAsciiLetter(text[end]) || text[end] == '_'))
        {
            end++;
        }

        if (end >= text.Length || text[end] != ':')
        {
            return FieldSyntax.None;
        }

        nameLength = end - start;
        if (SearchFieldNames.TryParse(text.Substring(start, nameLength), out field))
        {
            return FieldSyntax.Known;
        }

        field = SearchField.Text;
        if (text.AsSpan(end + 1).StartsWith("//", StringComparison.Ordinal))
        {
            nameLength = 0;
            return FieldSyntax.None;
        }

        return FieldSyntax.Unknown;
    }

    private static void Write(StringBuilder builder, SearchNode node)
    {
        switch (node)
        {
            case SearchTerm term:
                if (term.Field != SearchField.Text)
                {
                    builder.Append(SearchFieldNames.Canonical(term.Field)).Append(':');
                }

                if (term.IsPhrase)
                {
                    WritePhrase(builder, term.Value);
                }
                else
                {
                    builder.Append(term.Value);
                }

                break;
            case SearchNot not:
                builder.Append('-');
                WriteOperand(builder, not.Operand, parenthesize: not.Operand is SearchGroup);
                break;
            case SearchAnd and:
                for (int i = 0; i < and.Operands.Count; i++)
                {
                    if (i > 0)
                    {
                        builder.Append(' ');
                    }

                    // AND 的優先序高於 OR：AND 中的 OR 必須加上括號
                    WriteOperand(builder, and.Operands[i], parenthesize: and.Operands[i] is SearchOr);
                }

                break;
            case SearchOr or:
                for (int i = 0; i < or.Operands.Count; i++)
                {
                    if (i > 0)
                    {
                        builder.Append(" OR ");
                    }

                    Write(builder, or.Operands[i]);
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(node), node.GetType(), null);
        }
    }

    private static void WriteOperand(StringBuilder builder, SearchNode operand, bool parenthesize)
    {
        if (parenthesize)
        {
            builder.Append('(');
        }

        Write(builder, operand);
        if (parenthesize)
        {
            builder.Append(')');
        }
    }

    /// <summary>片語以雙引號包住；反斜線與雙引號前面加上反斜線，解析器把這兩種組合還原。</summary>
    private static void WritePhrase(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (char c in value)
        {
            if (c is '\\' or '"')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        builder.Append('"');
    }
}
