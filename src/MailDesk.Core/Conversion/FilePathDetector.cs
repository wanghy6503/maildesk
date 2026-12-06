namespace MailDesk.Core.Conversion;

/// <summary>
/// 找出文字中的檔案路徑：Windows 的磁碟路徑（<c>C:\…</c>、<c>C:/…</c>）、UNC 路徑（<c>\\伺服器\分享\…</c>），
/// 以及 Unix 的路徑（<c>/a/b</c> 至少兩段、<c>~/a</c>、<c>./a</c>、<c>../a</c>）。
/// </summary>
/// <remarks>
/// 路徑與網址一樣在空白、引號、角括號、控制字元與全形標點處結束，並去掉結尾的句讀；含空白的路徑只辨識到空白之前。
/// Windows 與 UNC 路徑的前一個字不得是 ASCII 英數或路徑符號（中文字可以，例如「路径是C:\…」）；
/// Unix 路徑必須在文字開頭、空白、標點或左括號之後，避免把「上/下/左」之類的中文斜線用法當成路徑。
/// </remarks>
internal static class FilePathDetector
{
    /// <summary>依出現順序列出互不重疊的路徑，每一項是（起點, 長度）。</summary>
    public static List<(int Start, int Length)> Find(string text)
    {
        var paths = new List<(int Start, int Length)>();
        if (text.AsSpan().IndexOfAny('/', '\\') < 0)
        {
            return paths;
        }

        for (int index = 0; index < text.Length; index++)
        {
            int length = WindowsPathAt(text, index);
            if (length == 0)
            {
                length = UnixPathAt(text, index);
            }

            if (length > 0)
            {
                paths.Add((index, length));
                index += length - 1;
            }
        }

        return paths;
    }

    private static int WindowsPathAt(string text, int index)
    {
        if (index > 0 && IsPathCharacterBefore(text[index - 1]))
        {
            return 0;
        }

        bool drive = index + 3 < text.Length
            && char.IsAsciiLetter(text[index]) && text[index + 1] == ':' && text[index + 2] is '\\' or '/';
        bool unc = index + 3 < text.Length
            && text[index] == '\\' && text[index + 1] == '\\' && char.IsLetterOrDigit(text[index + 2]);
        if (!drive && !unc)
        {
            return 0;
        }

        string token = Token(text, index);
        if (unc && token.IndexOf('\\', 2) < 0)
        {
            return 0;
        }

        return token.Length > 3 ? token.Length : 0;
    }

    private static int UnixPathAt(string text, int index)
    {
        char c = text[index];
        if (c is not ('/' or '~' or '.'))
        {
            return 0;
        }

        if (index > 0 && !(TextBoundaries.EndsToken(text[index - 1]) || text[index - 1] is '(' or '[' or '{' or '='))
        {
            return 0;
        }

        int bodyStart;
        int minimumSegments;
        if (c == '/')
        {
            (bodyStart, minimumSegments) = (index + 1, 2);
        }
        else if (string.CompareOrdinal(text, index, "~/", 0, 2) == 0 || string.CompareOrdinal(text, index, "./", 0, 2) == 0)
        {
            (bodyStart, minimumSegments) = (index + 2, 1);
        }
        else if (string.CompareOrdinal(text, index, "../", 0, 3) == 0)
        {
            (bodyStart, minimumSegments) = (index + 3, 1);
        }
        else
        {
            return 0;
        }

        string token = Token(text, index);
        int bodyLength = index + token.Length - bodyStart;
        if (bodyLength <= 0 || text[bodyStart] == '/')
        {
            return 0;
        }

        int segments = text.AsSpan(bodyStart, bodyLength).ToString()
            .Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
        return segments >= minimumSegments ? token.Length : 0;
    }

    /// <summary>從 <paramref name="index"/> 到下一個結束字元之前、去掉結尾句讀的文字。</summary>
    private static string Token(string text, int index)
    {
        int end = index;
        while (end < text.Length && !TextBoundaries.EndsToken(text[end]))
        {
            end++;
        }

        return TextBoundaries.TrimTrailingPunctuation(text[index..end]);
    }

    /// <summary>Windows 與 UNC 路徑前面緊接著這些字元時不是路徑的開頭（例如單字或另一個路徑的中間）。</summary>
    private static bool IsPathCharacterBefore(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' or '/' or '\\' or ':' or '@' or '%' or '+';
}
