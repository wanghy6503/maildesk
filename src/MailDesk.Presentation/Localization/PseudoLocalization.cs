using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MailDesk.Presentation.Localization;

/// <summary>
/// 假語系：只供開發與測試使用。介面文化設為 <see cref="Culture"/> 時，<see cref="StringTable"/> 取英文文字再轉換：
/// 前後加上方括號、母音加上變音符號、長度增加約三成。截圖中沒有方括號的文字就是沒有經過資源檔的文字，
/// 被裁掉的右括號則表示版面容不下較長的翻譯。
/// </summary>
public static partial class PseudoLocalization
{
    private const string Vowels = "aeiouyAEIOUY";
    private const string AccentedVowels = "áéíöüýÅÉÍÖÜÝ";
    private const char Padding = '·';

    /// <summary>Windows 保留給假語系的文化名稱。</summary>
    public static CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("qps-ploc");

    /// <summary>轉換的來源語言：英文的字數最多，加長後最接近最長的翻譯。</summary>
    internal static CultureInfo SourceCulture { get; } = CultureInfo.GetCultureInfo("en");

    /// <summary>轉換一段資源文字。格式化用的預留位置（例如 <c>{0}</c>、<c>{1:N0}</c>）與跳脫的大括號原樣保留。</summary>
    public static string Transform(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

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
