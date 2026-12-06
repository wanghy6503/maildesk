using System.Text;

namespace MailDesk.Core.Conversion;

/// <summary>判斷一段文字是否需要交給簡繁轉換引擎。</summary>
public static class ChineseText
{
    /// <summary>
    /// 文字含中日韓的表意文字、部首、注音、中日韓的符號與標點或相容形式時為 <see langword="true"/>。
    /// 沒有這些字元的文字（例如英文、數字、網址）經簡繁轉換一定不變，不必呼叫引擎，也不必載入引擎。
    /// </summary>
    public static bool MayNeedConversion(ReadOnlySpan<char> text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (rune.Value is (>= 0x2E80 and <= 0x2FDF)
                or (>= 0x3000 and <= 0x303F)
                or (>= 0x3100 and <= 0x31BF)
                or (>= 0x3400 and <= 0x4DBF)
                or (>= 0x4E00 and <= 0x9FFF)
                or (>= 0xF900 and <= 0xFAFF)
                or (>= 0xFE30 and <= 0xFE4F)
                or (>= 0x20000 and <= 0x3FFFF))
            {
                return true;
            }
        }

        return false;
    }
}
