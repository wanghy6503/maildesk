using System.Globalization;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 設計系統元件取用資源文字的共同入口：語言由目前執行緒的介面文化決定；介面文化是假語系（<c>qps-ploc</c>）時，
/// 取英文文字再轉換（前後加上方括號、母音加上變音符號、長度增加約三成），與應用程式其他部分的假語系一致。
/// 設計系統不參考其他專案，所以轉換在這裡另外實作；兩者產生相同結果由測試守住。
/// </summary>
internal static partial class InterfaceText
{
    private const string Vowels = "aeiouyAEIOUY";
    private const string AccentedVowels = "áéíöüýÅÉÍÖÜÝ";
    private const char Padding = '·';

    private static readonly CultureInfo Pseudo = CultureInfo.GetCultureInfo("qps-ploc");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    /// <exception cref="MissingManifestResourceException">索引鍵不存在；缺少的文字是程式錯誤，不以索引鍵代替顯示。</exception>
    public static string Get(ResourceManager resources, string key)
    {
        CultureInfo culture = CultureInfo.CurrentUICulture;
        bool pseudo = culture.Equals(Pseudo);
        string text = resources.GetString(key, pseudo ? English : culture)
            ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{resources.BaseName}'.");
        return pseudo ? Transform(text) : text;
    }

    private static string Transform(string text)
    {
        var builder = new StringBuilder(text.Length * 2);
        builder.Append('[');
        int start = 0;
        foreach (Match placeholder in FormatItem().Matches(text))
        {
            AppendAccented(builder, text.AsSpan(start, placeholder.Index - start));
            builder.Append(placeholder.Value);
            start = placeholder.Index + placeholder.Length;
        }

        AppendAccented(builder, text.AsSpan(start));
        builder.Append(' ').Append(Padding, (int)Math.Ceiling(text.Length * 0.3));
        builder.Append(']');
        return builder.ToString();
    }

    private static void AppendAccented(StringBuilder builder, ReadOnlySpan<char> text)
    {
        foreach (char character in text)
        {
            int vowel = Vowels.IndexOf(character, StringComparison.Ordinal);
            builder.Append(vowel < 0 ? character : AccentedVowels[vowel]);
        }
    }

    [GeneratedRegex(@"\{\{|\}\}|\{[^{}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex FormatItem();
}
