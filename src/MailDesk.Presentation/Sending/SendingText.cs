using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Sending;

/// <summary>寄送的狀態與原因的介面文字；寄送的通知與待寄匣共用。</summary>
public static class SendingText
{
    private static StringTable Text => SendingStrings.Table;

    /// <summary>需要處理的原因，接在「無法寄出：」之後。</summary>
    public static string AttentionReason(SubmissionAttentionReason reason) => Text["Reason." + reason];

    /// <summary>
    /// 提交失敗的細節（<see cref="SubmissionError.Reason"/>）：被拒的 SMTP 階段（Size、MailFrom、RcptTo、Data、MessageData）、
    /// 傳輸的非預期錯誤（Unexpected）與在提交中結束（Interrupted）各有說明，其他原因（連線的錯誤）使用一般的說明。
    /// </summary>
    public static string ErrorReason(string? reason) => reason switch
    {
        "Size" or "MailFrom" or "RcptTo" or "Data" or "MessageData" or "Unexpected" or "Interrupted" => Text["Error." + reason],
        _ => Text["Error.Other"],
    };

    /// <summary>收件者摘要：一位或兩位時列出名稱（沒有名稱時是位址），更多時列出前兩位與總人數。沒有收件者時是空字串。</summary>
    public static string RecipientSummary(IEnumerable<EmailAddress> recipients)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        List<string> names = [.. recipients.Select(address => string.IsNullOrWhiteSpace(address.DisplayName) ? address.Address : address.DisplayName.Trim())];
        return names.Count switch
        {
            0 => string.Empty,
            1 => Text.Format("Countdown.Recipients.One", names[0]),
            2 => Text.Format("Countdown.Recipients.Two", names[0], names[1]),
            _ => Text.Format("Countdown.Recipients.More", names[0], names[1], names.Count),
        };
    }
}
