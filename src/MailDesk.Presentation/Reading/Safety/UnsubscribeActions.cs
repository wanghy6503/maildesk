using System.Globalization;
using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading.Links;

namespace MailDesk.Presentation.Reading.Safety;

/// <summary>按下「退訂」之後的結果。</summary>
public enum UnsubscribeOutcome
{
    /// <summary>這封郵件沒有可以使用的退訂方式。</summary>
    NotAvailable,

    /// <summary>同一封郵件的退訂還在進行中（確認對話框還開著，或要求還在等待回應）；這次按下不做任何事。</summary>
    InProgress,

    /// <summary>使用者在確認對話框中取消。</summary>
    Cancelled,

    /// <summary>一鍵退訂的要求已被伺服器接受。</summary>
    Unsubscribed,

    /// <summary>一鍵退訂的要求失敗（伺服器拒絕、要求轉址、逾時或無法連線）；原因已以短暫通知說明。</summary>
    Failed,

    /// <summary>已以 <c>mailto:</c> 開成一封新信（使用者寄出之後才會退訂）。</summary>
    Composed,

    /// <summary>
    /// 已交給連結確認：退訂的網頁（經確認後以瀏覽器開啟），或無法開成新信時的 <c>mailto:</c>（確認畫面提供複製位址）。
    /// </summary>
    HandedToLink,
}

/// <summary>
/// 郵件卡片上的「退訂」：依退訂標頭選出的方式執行。一鍵退訂先以確認對話框顯示網域與說明，確認後送出要求，結果以短暫通知說明；
/// <c>mailto:</c> 以郵件所屬的帳號開成一封新信（不會自動寄出）；網頁經連結確認開啟（垃圾郵件中的郵件只有這一種）。
/// </summary>
/// <remarks>
/// 一個視窗一個：確認對話框與連結確認都顯示在建立它時給的服務所屬的視窗。所有成員都必須在介面執行緒上呼叫。
/// 取消照常擲出 <see cref="OperationCanceledException"/>。
/// </remarks>
public sealed class UnsubscribeActions
{
    private readonly ConfirmationService _confirmations;
    private readonly ToastService _toasts;
    private readonly LinkConfirmation _links;
    private readonly IOneClickUnsubscriber? _oneClick;
    private readonly Func<IComposeLauncher?> _composer;
    private readonly StringTable _text = MailSafetyStrings.Table;
    private readonly HashSet<MessageId> _running = [];

    /// <param name="confirmations">一鍵退訂的確認對話框。</param>
    /// <param name="toasts">結果的短暫通知。</param>
    /// <param name="links">網頁與無法開成新信的 <c>mailto:</c> 的連結確認。</param>
    /// <param name="oneClick">送出一鍵退訂；沒有時（例如以範例資料啟動）不提供一鍵退訂，依其餘的優先序選擇。</param>
    /// <param name="composer">
    /// 開啟新信的入口，第一次使用時才取得（撰寫介面在閱讀區之後建立）；沒有時傳回 <see langword="null"/>，<c>mailto:</c> 改交給連結確認。
    /// </param>
    public UnsubscribeActions(
        ConfirmationService confirmations,
        ToastService toasts,
        LinkConfirmation links,
        IOneClickUnsubscriber? oneClick = null,
        Func<IComposeLauncher?>? composer = null)
    {
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(links);
        _confirmations = confirmations;
        _toasts = toasts;
        _links = links;
        _oneClick = oneClick;
        _composer = composer ?? (() => null);
    }

    /// <summary>這封郵件的退訂方式；<see cref="UnsubscribeMethodKind.None"/> 時卡片不提供「退訂」。</summary>
    public UnsubscribeMethod MethodFor(ThreadMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.IsDraft
            ? UnsubscribeMethod.None
            : ListUnsubscribe.Choose(message.ListUnsubscribe, message.ListUnsubscribePost, message.HasJunkPlacement, oneClickAvailable: _oneClick is not null);
    }

    /// <summary>以這封郵件的退訂方式退訂。</summary>
    /// <param name="account">郵件所屬的帳號；<c>mailto:</c> 的新信以它寄出（退訂的是這個帳號收信的位址）。</param>
    /// <param name="message">郵件。</param>
    /// <param name="cancellationToken">取消（例如視窗關閉）。</param>
    public async Task<UnsubscribeOutcome> UnsubscribeAsync(AccountId account, ThreadMessage message, CancellationToken cancellationToken)
    {
        UnsubscribeMethod method = MethodFor(message);
        switch (method.Kind)
        {
            case UnsubscribeMethodKind.OneClick:
                return await OneClickAsync(message.Id, method.Target, cancellationToken);
            case UnsubscribeMethodKind.Mail:
                if (Mailto.TryParse(method.Target, out MailtoMessage? mailto)
                    && _composer() is { } launcher
                    && await launcher.NewMessageAsync(account, mailto, cancellationToken))
                {
                    _toasts.Show(new Toast(_text["UnsubscribeComposed"]));
                    return UnsubscribeOutcome.Composed;
                }

                await _links.HandleAsync(new LinkRequest(method.Target, IsUserInitiated: true));
                return UnsubscribeOutcome.HandedToLink;
            case UnsubscribeMethodKind.Web:
                await _links.HandleAsync(new LinkRequest(method.Target, IsUserInitiated: true, FromJunkMail: message.HasJunkPlacement));
                return UnsubscribeOutcome.HandedToLink;
            default:
                return UnsubscribeOutcome.NotAvailable;
        }
    }

    private async Task<UnsubscribeOutcome> OneClickAsync(MessageId message, string address, CancellationToken cancellationToken)
    {
        if (_oneClick is null || !LinkTarget.TryCreate(address, out LinkTarget? target) || target.WebAddress is not { } url)
        {
            return UnsubscribeOutcome.NotAvailable;
        }

        // 確認對話框開著或要求還在等待時再按一次不再排第二個對話框，也不重複送出
        if (!_running.Add(message))
        {
            return UnsubscribeOutcome.InProgress;
        }

        try
        {
            var details = new StringBuilder(_text.Format("UnsubscribeMessage", target.Domain));
            if (target.IsInternationalized)
            {
                details.Append('\n').Append(_text.Format("UnsubscribePunycode", target.AsciiDomain));
            }

            ConfirmationResult choice = await _confirmations.ConfirmAsync(new ConfirmationRequest(
                _text.Format("UnsubscribeTitle", target.Domain),
                details.ToString(),
                _text["UnsubscribeConfirm"]));
            if (choice.Choice != ConfirmationChoice.Primary)
            {
                return UnsubscribeOutcome.Cancelled;
            }

            _toasts.Show(new Toast(_text.Format("UnsubscribeSending", target.Domain)));
            OneClickUnsubscribeResult result = await _oneClick.UnsubscribeAsync(url, cancellationToken);
            _toasts.Show(new Toast(ResultText(result, target.Domain)));
            return result.Outcome == OneClickUnsubscribeOutcome.Succeeded ? UnsubscribeOutcome.Unsubscribed : UnsubscribeOutcome.Failed;
        }
        finally
        {
            _running.Remove(message);
        }
    }

    private string ResultText(OneClickUnsubscribeResult result, string domain) => result.Outcome switch
    {
        OneClickUnsubscribeOutcome.Succeeded => _text.Format("UnsubscribeSucceeded", domain),
        OneClickUnsubscribeOutcome.Redirected => _text.Format("UnsubscribeRedirected", domain),
        OneClickUnsubscribeOutcome.Refused => _text.Format("UnsubscribeRefused", domain, result.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "?"),
        OneClickUnsubscribeOutcome.TimedOut => _text.Format("UnsubscribeTimedOut", domain),
        _ => _text.Format("UnsubscribeUnreachable", domain),
    };
}
