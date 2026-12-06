using System.Collections.Frozen;
using System.Text;

namespace MailDesk.Core.Ai.Reading;

/// <summary>本機偵測到的郵件主要語言。</summary>
public enum DetectedLanguage
{
    TraditionalChinese,
    SimplifiedChinese,
    Japanese,
    Korean,
    English,

    /// <summary>英文以外、以拉丁字母書寫的語言（法文、德文、西班牙文等）。</summary>
    OtherLatin,

    /// <summary>以西里爾字母書寫的語言（俄文、烏克蘭文等）。</summary>
    Cyrillic,

    /// <summary>其他書寫系統（阿拉伯文、泰文等）。</summary>
    Other,
}

/// <summary>
/// 依書寫系統與常用字判斷文字的主要語言，完全在本機執行、不外傳；閱讀助手以它決定是否提示翻譯。
/// </summary>
/// <remarks>
/// <para>只計算字母（標點、數字、空白與符號不算）。字母少於 <see cref="MinimumLetters"/> 個時不判斷。</para>
/// <para>
/// 比較書寫系統時，一個中日韓字元以 <see cref="CjkWeight"/> 個字母計（一個漢字約等於一個英文單字），所以夾雜英文詞彙的中文仍判斷為中文。
/// 中日韓之中：韓文字母多於漢字與假名的合計是韓文；假名至少佔漢字與假名的十分之一是日文；其餘是中文，
/// 再以只出現在繁體或只出現在簡體的常用字數量判斷繁簡（簡體的字較多才是簡體，所以沒有任何區別字時是繁體）。
/// 拉丁字母之中：英文的常用功能詞佔全部單字至少 <see cref="EnglishWordRatio"/> 是英文，否則是其他拉丁語系。
/// </para>
/// </remarks>
public static class AiLanguageDetector
{
    /// <summary>判斷需要的最少字母數。</summary>
    public const int MinimumLetters = 50;

    /// <summary>比較書寫系統時，一個中日韓字元相當的字母數。</summary>
    public const int CjkWeight = 3;

    /// <summary>判斷為英文需要的功能詞比例。</summary>
    public const double EnglishWordRatio = 0.1;

    // 只出現在繁體的常用字：這們個來說時會為對發現開關問題與東車長門間見電話學國過還進動實點從讓給經應該號謝請單價錢買賣處認識寫讀聽覺歡幫業務議確項報記預計機樣
    private static readonly FrozenSet<char> TraditionalOnly = FrozenSet.Create(
        "\u9019\u5011\u500B\u4F86\u8AAA\u6642\u6703\u70BA\u5C0D\u767C\u73FE\u958B\u95DC\u554F\u984C\u8207\u6771\u8ECA\u9577\u9580\u9593\u898B\u96FB\u8A71\u5B78\u570B\u904E\u9084\u9032\u52D5\u5BE6\u9EDE\u5F9E\u8B93\u7D66\u7D93\u61C9\u8A72\u865F\u8B1D\u8ACB\u55AE\u50F9\u9322\u8CB7\u8CE3\u8655\u8A8D\u8B58\u5BEB\u8B80\u807D\u89BA\u6B61\u5E6B\u696D\u52D9\u8B70\u78BA\u9805\u5831\u8A18\u9810\u8A08\u6A5F\u6A23".ToCharArray());

    // 只出現在簡體的常用字（與上面一一對應）：这们个来说时会为对发现开关问题与东车长门间见电话学国过还进动实点从让给经应该号谢请单价钱买卖处认识写读听觉欢帮业务议确项报记预计机样
    private static readonly FrozenSet<char> SimplifiedOnly = FrozenSet.Create(
        "\u8FD9\u4EEC\u4E2A\u6765\u8BF4\u65F6\u4F1A\u4E3A\u5BF9\u53D1\u73B0\u5F00\u5173\u95EE\u9898\u4E0E\u4E1C\u8F66\u957F\u95E8\u95F4\u89C1\u7535\u8BDD\u5B66\u56FD\u8FC7\u8FD8\u8FDB\u52A8\u5B9E\u70B9\u4ECE\u8BA9\u7ED9\u7ECF\u5E94\u8BE5\u53F7\u8C22\u8BF7\u5355\u4EF7\u94B1\u4E70\u5356\u5904\u8BA4\u8BC6\u5199\u8BFB\u542C\u89C9\u6B22\u5E2E\u4E1A\u52A1\u8BAE\u786E\u9879\u62A5\u8BB0\u9884\u8BA1\u673A\u6837".ToCharArray());

    // 英文特有的常用功能詞：在其他拉丁語系中很少作為獨立的單字出現
    private static readonly FrozenSet<string> EnglishWords = FrozenSet.Create(
        StringComparer.Ordinal,
        "the", "and", "of", "to", "you", "your", "for", "that", "this", "with", "have", "has", "will", "would", "please", "we", "our",
        "are", "is", "it", "from", "be", "can", "not", "thanks", "thank", "regards", "hi", "hello", "they", "their", "which", "about");

    /// <summary>
    /// 判斷文字的主要語言；字母少於 <see cref="MinimumLetters"/> 個時為 <see langword="null"/>（不判斷）。
    /// 呼叫端應傳入郵件自己的新內容（去掉引文），引文的語言可能與郵件不同。
    /// </summary>
    public static DetectedLanguage? Detect(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        long han = 0, kana = 0, hangul = 0, latin = 0, cyrillic = 0, other = 0, traditional = 0, simplified = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(rune))
            {
                continue;
            }

            int code = rune.Value;
            if (IsHan(code))
            {
                han++;
                if (rune.IsBmp)
                {
                    char c = (char)code;
                    traditional += TraditionalOnly.Contains(c) ? 1 : 0;
                    simplified += SimplifiedOnly.Contains(c) ? 1 : 0;
                }
            }
            else if (IsKana(code))
            {
                kana++;
            }
            else if (IsHangul(code))
            {
                hangul++;
            }
            else if (IsLatin(code))
            {
                latin++;
            }
            else if (code is >= 0x0400 and <= 0x052F)
            {
                cyrillic++;
            }
            else
            {
                other++;
            }
        }

        if (han + kana + hangul + latin + cyrillic + other < MinimumLetters)
        {
            return null;
        }

        long cjk = (han + kana + hangul) * CjkWeight;
        if (cjk >= latin && cjk >= cyrillic && cjk >= other)
        {
            if (hangul > han + kana)
            {
                return DetectedLanguage.Korean;
            }

            if (kana * 10 >= han + kana)
            {
                return DetectedLanguage.Japanese;
            }

            return simplified > traditional ? DetectedLanguage.SimplifiedChinese : DetectedLanguage.TraditionalChinese;
        }

        if (latin >= cyrillic && latin >= other)
        {
            return IsEnglish(text) ? DetectedLanguage.English : DetectedLanguage.OtherLatin;
        }

        return cyrillic >= other ? DetectedLanguage.Cyrillic : DetectedLanguage.Other;
    }

    /// <summary>
    /// 語言的代碼，用於「不再提示」的設定：<c>zh-Hant</c>、<c>zh-Hans</c>、<c>ja</c>、<c>ko</c>、<c>en</c>、<c>latin</c>、<c>cyrillic</c>、<c>other</c>。
    /// </summary>
    public static string Code(DetectedLanguage language) => language switch
    {
        DetectedLanguage.TraditionalChinese => "zh-Hant",
        DetectedLanguage.SimplifiedChinese => "zh-Hans",
        DetectedLanguage.Japanese => "ja",
        DetectedLanguage.Korean => "ko",
        DetectedLanguage.English => "en",
        DetectedLanguage.OtherLatin => "latin",
        DetectedLanguage.Cyrillic => "cyrillic",
        _ => "other",
    };

    private static bool IsEnglish(string text)
    {
        int words = 0;
        int english = 0;
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            bool letter = i < text.Length && (char.IsLetter(text[i]) || text[i] == '\'');
            if (letter && start < 0)
            {
                start = i;
            }
            else if (!letter && start >= 0)
            {
                words++;
                if (EnglishWords.Contains(text[start..i].ToLowerInvariant()))
                {
                    english++;
                }

                start = -1;
            }
        }

        return words > 0 && english >= words * EnglishWordRatio;
    }

    private static bool IsHan(int code) =>
        code is (>= 0x4E00 and <= 0x9FFF) or (>= 0x3400 and <= 0x4DBF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x3FFFF);

    private static bool IsKana(int code) => code is (>= 0x3040 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9D);

    private static bool IsHangul(int code) => code is (>= 0xAC00 and <= 0xD7AF) or (>= 0x1100 and <= 0x11FF) or (>= 0x3130 and <= 0x318F);

    private static bool IsLatin(int code) => code is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= 0x00C0 and <= 0x024F) or (>= 0x1E00 and <= 0x1EFF);
}
