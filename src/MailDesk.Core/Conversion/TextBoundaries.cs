namespace MailDesk.Core.Conversion;

/// <summary>網址與檔案路徑共用的邊界規則。</summary>
internal static class TextBoundaries
{
    /// <summary>網址與路徑在空白、引號、角括號、控制字元與全形標點處結束。</summary>
    public static bool EndsToken(char c) =>
        char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"' or '\'' or '`'
        || c is >= (char)0x3000 and <= (char)0x303F
        || c is >= (char)0xFF01 and <= (char)0xFF0F
        || c is >= (char)0xFF1A and <= (char)0xFF20
        || c is >= (char)0xFF3B and <= (char)0xFF40
        || c is >= (char)0xFF5B and <= (char)0xFF65;

    /// <summary>去掉結尾的句讀；右括號只在其中沒有對應的左括號時才去掉。</summary>
    public static string TrimTrailingPunctuation(string token)
    {
        int end = token.Length;
        while (end > 0)
        {
            char last = token[end - 1];
            if (last is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '"' or '*')
            {
                end--;
            }
            else if (last is ')' or ']' or '}' && Count(token, end, Opening(last)) < Count(token, end, last))
            {
                end--;
            }
            else
            {
                break;
            }
        }

        return token[..end];
    }

    private static char Opening(char closing) => closing switch
    {
        ')' => '(',
        ']' => '[',
        _ => '{',
    };

    private static int Count(string text, int end, char c) => text.AsSpan(0, end).Count(c);
}
