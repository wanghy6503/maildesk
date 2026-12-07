using System.Text;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Notifications;

/// <summary>
/// 通知文字要套用的台灣繁體顯示的轉換。與清單使用同一個服務，所以通知與清單看到的是同樣的文字。
/// </summary>
/// <remarks>第一次以轉換的模式呼叫時可能等待轉換引擎載入，所以不要在介面執行緒上呼叫。</remarks>
public interface INotificationTextConversion
{
    /// <summary>依帳號的有效模式轉換一段短文字；不轉換或轉換失敗時傳回原文。</summary>
    string Convert(AccountId account, string text);
}

/// <summary><see cref="INotificationTextConversion"/> 的實作，直接使用顯示轉換的服務。</summary>
public sealed class DisplayNotificationTextConversion : INotificationTextConversion
{
    private readonly IDisplayConversion _conversion;

    /// <param name="conversion">台灣繁體顯示的設定與轉換。</param>
    public DisplayNotificationTextConversion(IDisplayConversion conversion)
    {
        ArgumentNullException.ThrowIfNull(conversion);
        _conversion = conversion;
    }

    public string Convert(AccountId account, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        DisplayConversionSnapshot snapshot = _conversion.Current;
        ChineseConversionMode mode = snapshot.ModeFor(account);
        return !snapshot.IsEnabled || mode == ChineseConversionMode.Off ? text : _conversion.ConvertText(text, mode);
    }
}

/// <summary>通知文字的整理：主旨的清理、摘要的長度與寄件者的名稱。</summary>
public static class NotificationText
{
    /// <summary>摘要最多顯示這麼多個字元。</summary>
    public const int SummaryLength = 120;

    /// <summary>
    /// 主旨的清理：去掉控制字元（標頭折行留下的換行與定位字元也在內），把連續的空白收成一個空格，並去掉前後的空白。
    /// 通知只有一行的空間，換行與重複的空白只會讓文字被截斷得更早。
    /// </summary>
    public static string CleanSubject(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var builder = new StringBuilder(subject.Length);
        bool pendingSpace = false;
        foreach (char character in subject)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 摘要：與主旨一樣清理之後取前 <see cref="SummaryLength"/> 個字元；截斷時不會切開一個字元的兩個半對。
    /// </summary>
    public static string Summarize(string snippet)
    {
        ArgumentNullException.ThrowIfNull(snippet);
        string cleaned = CleanSubject(snippet);
        if (cleaned.Length <= SummaryLength)
        {
            return cleaned;
        }

        int length = char.IsHighSurrogate(cleaned[SummaryLength - 1]) ? SummaryLength - 1 : SummaryLength;
        return cleaned[..length];
    }

    /// <summary>
    /// 寄件者顯示的名稱：有顯示名稱時是顯示名稱，否則是位址；兩者都是空白時是空字串。
    /// 名稱與位址是用來辨識的資訊，不套用台灣繁體顯示的轉換。
    /// </summary>
    public static string SenderName(EmailAddress sender)
    {
        ArgumentNullException.ThrowIfNull(sender);
        return !string.IsNullOrWhiteSpace(sender.DisplayName) ? sender.DisplayName.Trim()
            : !string.IsNullOrWhiteSpace(sender.Address) ? sender.Address.Trim()
            : string.Empty;
    }

    /// <summary>以目前文化的清單分隔字元把名稱串起來。</summary>
    public static string Join(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return string.Join(NotificationStrings.Get("ListSeparator"), names);
    }
}
