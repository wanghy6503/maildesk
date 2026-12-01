using System.Windows;
using System.Windows.Media;
using MailDesk.DesignSystem.Tokens;

namespace MailDesk.DesignSystem.Theming;

/// <summary>各主題下每個色彩 token 的實際色值。</summary>
public static class TokenColors
{
    /// <summary>
    /// 高對比 token 可以使用的 Windows 系統色，以及它們在 WPF <see cref="SystemColors"/> 中對應的成員名稱。
    /// 按鈕表面與按鈕文字在 WPF 中稱為 Control 與 ControlText，超連結色稱為 HotTrack。
    /// </summary>
    public static IReadOnlyDictionary<string, string> SystemColorMembers { get; } = new Dictionary<string, string>
    {
        ["Window"] = nameof(SystemColors.WindowColor),
        ["WindowText"] = nameof(SystemColors.WindowTextColor),
        ["Highlight"] = nameof(SystemColors.HighlightColor),
        ["HighlightText"] = nameof(SystemColors.HighlightTextColor),
        ["ButtonFace"] = nameof(SystemColors.ControlColor),
        ["ButtonText"] = nameof(SystemColors.ControlTextColor),
        ["GrayText"] = nameof(SystemColors.GrayTextColor),
        ["Hotlight"] = nameof(SystemColors.HotTrackColor),
    };

    /// <summary>淺色或深色主題的色值，直接取自來源檔。</summary>
    public static Dictionary<string, Color> ForTheme(DesignTokens tokens, ThemeVariant variant) => variant switch
    {
        ThemeVariant.Light => tokens.Colors.ToDictionary(token => token.Name, token => ColorMath.Parse(token.Light)),
        ThemeVariant.Dark => tokens.Colors.ToDictionary(token => token.Name, token => ColorMath.Parse(token.Dark)),
        _ => tokens.Colors.ToDictionary(token => token.Name, token => HighContrast(token.HighContrast)),
    };

    /// <summary>高對比的值：系統色取使用者目前的實際值，寫死的色碼照來源檔。</summary>
    public static Color HighContrast(string value)
    {
        if (ColorMath.IsColorLiteral(value))
        {
            return ColorMath.Parse(value);
        }

        string member = SystemColorMembers.TryGetValue(value, out string? name)
            ? name
            : throw new KeyNotFoundException($"'{value}' is not a supported system color.");
        return (Color)typeof(SystemColors).GetProperty(member)!.GetValue(null)!;
    }
}
