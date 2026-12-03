using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace MailDesk.Infrastructure.Mime;

/// <summary>
/// 郵件宣告的字元集名稱到 .NET 編碼的對應。舊式編碼直接向字碼頁提供者取得，不依賴整個程序是否登錄過它。
/// </summary>
internal static class MailCharsets
{
    /// <summary>
    /// 郵件中常見、但 .NET 不認得或對應到較小字元集的名稱，對應到實際使用的編碼。
    /// 簡體的名稱都使用 GB18030（GB2312 與 GBK 的超集），郵件軟體宣告 GB2312 卻送出 GBK 字元的情形很常見；
    /// 韓文的名稱都使用字碼頁 949（EUC-KR 的超集）；Latin-1 與 US-ASCII 使用 windows-1252，
    /// 因為宣告它們的郵件中 0x80 到 0x9F 實際上都是 windows-1252 的標點，不是看不見的控制字元。
    /// 香港增補字符集沒有對應的 .NET 編碼，以 Big5 解碼，增補的字元會成為替代字元。
    /// </summary>
    private static readonly Dictionary<string, int> Aliases = new(StringComparer.Ordinal)
    {
        ["utf8"] = 65001,
        ["utf-8"] = 65001,
        ["x-utf-8"] = 65001,
        ["unicode-1-1-utf-8"] = 65001,
        ["us-ascii"] = 1252,
        ["ascii"] = 1252,
        ["ansi_x3.4-1968"] = 1252,
        ["iso-8859-1"] = 1252,
        ["iso8859-1"] = 1252,
        ["iso_8859-1"] = 1252,
        ["latin1"] = 1252,
        ["l1"] = 1252,
        ["cp819"] = 1252,
        ["gb2312"] = 54936,
        ["gb_2312-80"] = 54936,
        ["csgb2312"] = 54936,
        ["euc-cn"] = 54936,
        ["x-euc-cn"] = 54936,
        ["gbk"] = 54936,
        ["x-gbk"] = 54936,
        ["cp936"] = 54936,
        ["ms936"] = 54936,
        ["windows-936"] = 54936,
        ["chinese"] = 54936,
        ["gb18030"] = 54936,
        ["big5"] = 950,
        ["big-5"] = 950,
        ["big5-hkscs"] = 950,
        ["cn-big5"] = 950,
        ["csbig5"] = 950,
        ["x-x-big5"] = 950,
        ["x-big5"] = 950,
        ["cp950"] = 950,
        ["ms950"] = 950,
        ["windows-950"] = 950,
        ["ks_c_5601-1987"] = 949,
        ["ks_c_5601-1989"] = 949,
        ["ks_c_5601"] = 949,
        ["ksc5601"] = 949,
        ["ksc_5601"] = 949,
        ["euc-kr"] = 949,
        ["cseuckr"] = 949,
        ["korean"] = 949,
        ["cp949"] = 949,
        ["windows-949"] = 949,
        ["uhc"] = 949,
        ["shift_jis"] = 932,
        ["shift-jis"] = 932,
        ["sjis"] = 932,
        ["x-sjis"] = 932,
        ["ms_kanji"] = 932,
        ["csshiftjis"] = 932,
        ["windows-31j"] = 932,
        ["cp932"] = 932,
        ["ms932"] = 932,
    };

    /// <summary>
    /// 把宣告的名稱解析成編碼：去掉前後的空白、引號與分號後不分大小寫比對別名表，
    /// 其次是 <c>cp1252</c>、<c>windows-1250</c> 等字碼頁編號的寫法，最後交給字碼頁提供者與內建編碼。
    /// </summary>
    /// <param name="declared">宣告的名稱；沒有時解析失敗。</param>
    /// <param name="encoding">解析出的編碼。</param>
    /// <returns>是否認得這個名稱。</returns>
    public static bool TryResolve(string? declared, [NotNullWhen(true)] out Encoding? encoding)
    {
        encoding = null;
        string name = Clean(declared).ToLowerInvariant();
        if (name.Length == 0)
        {
            return false;
        }

        if (Aliases.TryGetValue(name, out int codePage) || TryParseCodePage(name, out codePage))
        {
            encoding = ByCodePage(codePage);
            return encoding is not null;
        }

        try
        {
            encoding = CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// 寫入 MIME 部分的字元集：認得時是實際使用之編碼的標準名稱（例如 <c>x-gbk</c> 成為 <c>gb18030</c>），
    /// 讓之後依名稱解碼的程式都得到同樣的結果；不認得時保留宣告的值（去掉空白與引號）供診斷；沒有宣告時為 <see langword="null"/>。
    /// </summary>
    public static string? Normalize(string? declared, out bool recognized)
    {
        recognized = TryResolve(declared, out Encoding? encoding);
        if (recognized)
        {
            return encoding!.WebName.ToLowerInvariant();
        }

        string cleaned = Clean(declared);
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>解碼文字時遇到無效的位元組，以 U+FFFD 標示，不擲出例外也不默默換成問號。</summary>
    public static Encoding Lenient(Encoding encoding)
    {
        if (encoding.DecoderFallback is DecoderReplacementFallback { DefaultString: "�" })
        {
            return encoding;
        }

        var lenient = (Encoding)encoding.Clone();
        lenient.DecoderFallback = new DecoderReplacementFallback("�");
        return lenient;
    }

    /// <summary>windows-1252；字碼頁提供者一定有它。</summary>
    public static Encoding Windows1252 => ByCodePage(1252)!;

    private static string Clean(string? declared) =>
        declared is null ? string.Empty : declared.Trim().Trim('"', '\'', ';').Trim();

    private static Encoding? ByCodePage(int codePage)
    {
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary><c>cp1251</c>、<c>x-cp1250</c>、<c>ms874</c>、<c>windows-1250</c> 等以字碼頁編號命名的寫法。</summary>
    private static bool TryParseCodePage(string name, out int codePage)
    {
        codePage = 0;
        ReadOnlySpan<char> text = name.StartsWith("x-", StringComparison.Ordinal) ? name.AsSpan(2) : name.AsSpan();
        foreach (string prefix in (ReadOnlySpan<string>)["windows-", "cp", "ms"])
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                ReadOnlySpan<char> digits = text[prefix.Length..];
                return digits.Length is >= 3 and <= 5
                    && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out codePage);
            }
        }

        return false;
    }
}
