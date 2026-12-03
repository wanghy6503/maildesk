using System.Text;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reading.Links;

/// <summary>
/// 開啟連結前的確認畫面的內容：實際的網址、醒目的網域（標題）、國際化網域的 punycode、文字與網址不符的警告，以及可以選擇的動作。
/// 以應用程式的確認對話框呈現（<see cref="ToConfirmationRequest"/>）：主要動作是「開啟」（<c>mailto:</c> 是「複製位址」），
/// 第三個動作是「複製連結」，核取項目是「這個網域不再詢問」。
/// </summary>
public sealed class LinkConfirmationViewModel
{
    private readonly StringTable _text = LinkStrings.Table;

    /// <param name="target">要開啟的連結。</param>
    /// <param name="linkText">連結的文字；拿不到時（例如郵件框架中的點擊）傳入 <see langword="null"/>，此時不檢查文字與網址是否相符。</param>
    /// <param name="fromJunkMail">連結來自垃圾郵件中的郵件。</param>
    public LinkConfirmationViewModel(LinkTarget target, string? linkText, bool fromJunkMail)
    {
        ArgumentNullException.ThrowIfNull(target);
        Target = target;
        MismatchedTextDomain = target.Kind == LinkKind.Web ? LinkText.MismatchedHost(linkText, target.AsciiDomain) : null;
        CanRememberDomain = target.Kind == LinkKind.Web && !fromJunkMail && MismatchedTextDomain is null;
    }

    public LinkTarget Target { get; }

    /// <summary>連結的文字看起來是另一個網域時，文字中的網域；否則為 <see langword="null"/>。</summary>
    public string? MismatchedTextDomain { get; }

    /// <summary>
    /// 提供「這個網域不再詢問」。垃圾郵件中的郵件與有警告的連結不提供，<c>mailto:</c> 也不提供
    /// （它不會離開應用程式）。
    /// </summary>
    public bool CanRememberDomain { get; }

    /// <summary>標題；網址的連結以網域為主角。</summary>
    public string Title => Target.Kind == LinkKind.Mail
        ? _text["MailTitle"]
        : _text.Format("WebTitle", Target.Domain);

    /// <summary>內文：網址（或位址）、國際化網域的說明與警告，各占一行。</summary>
    public string Message
    {
        get
        {
            if (Target.Kind == LinkKind.Mail)
            {
                return _text.Format("MailAddress", Target.MailAddress);
            }

            var message = new StringBuilder(_text.Format("WebAddress", Target.Address));
            if (Target.IsInternationalized)
            {
                message.Append('\n').Append(_text.Format("WebPunycode", Target.AsciiDomain));
            }

            if (Warning is { } warning)
            {
                message.Append('\n').Append(warning);
            }

            return message.ToString();
        }
    }

    /// <summary>文字與網址不符的警告；沒有時為 <see langword="null"/>。</summary>
    public string? Warning => MismatchedTextDomain is { } shown ? _text.Format("WebMismatch", shown, Target.Domain) : null;

    /// <summary>主要動作的文字：「開啟」，<c>mailto:</c> 是「複製位址」。</summary>
    public string PrimaryText => Target.Kind == LinkKind.Mail ? _text["MailCopy"] : _text["WebOpen"];

    /// <summary>「複製連結」；<c>mailto:</c> 沒有第三個動作。</summary>
    public string? CopyText => Target.Kind == LinkKind.Mail ? null : _text["WebCopy"];

    /// <summary>「這個網域不再詢問」；不提供時為 <see langword="null"/>。</summary>
    public string? RememberText => CanRememberDomain ? _text["WebRemember"] : null;

    /// <summary>交給確認對話框的請求。</summary>
    public ConfirmationRequest ToConfirmationRequest() => new(Title, Message, PrimaryText)
    {
        SecondaryText = CopyText,
        DontAskAgainText = RememberText,
    };
}
