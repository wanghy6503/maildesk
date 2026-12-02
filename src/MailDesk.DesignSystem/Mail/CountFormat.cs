using System.Globalization;

namespace MailDesk.DesignSystem.Mail;

/// <summary>數量與徽章的顯示文字：零或負數不顯示，超過 999 顯示「999+」。</summary>
public static class CountFormat
{
    private const int Maximum = 999;

    public static string Format(int count) => count switch
    {
        <= 0 => string.Empty,
        > Maximum => Maximum.ToString(CultureInfo.CurrentCulture) + "+",
        _ => count.ToString(CultureInfo.CurrentCulture),
    };
}
