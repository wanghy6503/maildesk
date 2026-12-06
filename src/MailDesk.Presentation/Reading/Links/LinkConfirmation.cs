using MailDesk.Core.Compose;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Reading.Links;

/// <summary>使用者要開啟的一個連結。</summary>
/// <param name="Address">連結的網址，原樣傳入（瀏覽器回報的字串）。</param>
/// <param name="IsUserInitiated">由使用者的動作引發（按下連結、右鍵選單的「開啟連結」）。</param>
/// <param name="LinkText">連結的文字；拿不到時為 <see langword="null"/>，此時不檢查文字與網址是否相符。</param>
/// <param name="FromJunkMail">連結所在的內容有郵件在垃圾郵件中；成立時不提供「這個網域不再詢問」，已設為不再詢問的網域也照樣確認。</param>
public sealed record LinkRequest(string Address, bool IsUserInitiated, string? LinkText = null, bool FromJunkMail = false);

/// <summary>處理一個連結的結果。</summary>
public enum LinkOutcome
{
    /// <summary>不是使用者引發的，或協定不是 <c>http</c>、<c>https</c>、<c>mailto</c>：沒有確認也沒有開啟。呼叫端記錄（不含網址）。</summary>
    Ignored,

    /// <summary>使用者取消。</summary>
    Cancelled,

    /// <summary>已交給系統瀏覽器。</summary>
    Opened,

    /// <summary>交給系統瀏覽器失敗。</summary>
    OpenFailed,

    /// <summary>已把連結或位址複製到剪貼簿。</summary>
    Copied,

    /// <summary>複製到剪貼簿失敗（剪貼簿被其他程式占用）。</summary>
    CopyFailed,

    /// <summary><c>mailto:</c> 連結已開啟成一封新信（不會寄出，使用者仍要自己按下寄送）。</summary>
    Composed,
}

/// <summary>以 <c>mailto:</c> 連結的內容開始寫一封新信。</summary>
public interface IMailtoComposer
{
    /// <summary>開啟新信的撰寫檢視並帶入收件者、主旨與內文；無法開啟（沒有撰寫的服務或沒有帳號）時傳回 <see langword="false"/>。</summary>
    Task<bool> ComposeAsync(MailtoMessage message);
}

/// <summary>以系統預設的瀏覽器開啟網址，不經過命令列直譯。只會收到 <c>http</c> 與 <c>https</c> 網址。</summary>
public interface IExternalLinkOpener
{
    /// <summary>開啟網址；成功交給系統時傳回 <see langword="true"/>。</summary>
    bool TryOpen(Uri address);
}

/// <summary>把文字放到系統剪貼簿。</summary>
public interface ITextClipboard
{
    /// <summary>放入文字；剪貼簿被其他程式占用而無法寫入時傳回 <see langword="false"/>。</summary>
    bool TrySetText(string text);
}

/// <summary>
/// 開啟郵件中的連結：只有使用者引發的 <c>http</c>、<c>https</c>、<c>mailto</c> 進入確認，其餘一律忽略。
/// 確認顯示實際的網址與網域，「開啟」以系統瀏覽器開啟。<c>mailto:</c> 有撰寫的入口時直接開成一封新信（只是草稿，不需要確認），
/// 沒有時（例如以範例資料啟動）只能複製位址。
/// 網域已設為不再詢問、沒有警告、也不是垃圾郵件時，直接開啟不再確認。
/// </summary>
/// <remarks>一個視窗一個：確認對話框顯示在建立它時給的 <see cref="ConfirmationService"/> 所屬的視窗。只能在介面執行緒上使用。</remarks>
public sealed class LinkConfirmation
{
    private readonly ConfirmationService _confirmations;
    private readonly IExternalLinkOpener _opener;
    private readonly ITextClipboard _clipboard;
    private readonly TrustedLinkDomains _trusted;
    private readonly IMailtoComposer? _composer;

    /// <param name="confirmations">顯示確認對話框的服務（決定對話框出現在哪個視窗）。</param>
    /// <param name="opener">以系統瀏覽器開啟網址。</param>
    /// <param name="clipboard">複製連結或位址。</param>
    /// <param name="trusted">設為不再詢問的網域。</param>
    /// <param name="composer"><c>mailto:</c> 連結開成新信的入口；沒有時 <c>mailto:</c> 只能複製位址。</param>
    public LinkConfirmation(ConfirmationService confirmations, IExternalLinkOpener opener, ITextClipboard clipboard, TrustedLinkDomains trusted, IMailtoComposer? composer = null)
    {
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(opener);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(trusted);
        _confirmations = confirmations;
        _opener = opener;
        _clipboard = clipboard;
        _trusted = trusted;
        _composer = composer;
    }

    /// <summary>處理一個連結；不擲出例外（確認對話框顯示失敗除外）。</summary>
    public async Task<LinkOutcome> HandleAsync(LinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.IsUserInitiated || !LinkTarget.TryCreate(request.Address, out LinkTarget? target))
        {
            return LinkOutcome.Ignored;
        }

        // 撰寫的入口無法開啟新信時（例如以範例資料啟動、沒有帳號），退回原本的確認，至少可以複製位址
        if (target.Kind == LinkKind.Mail && _composer is not null && Mailto.TryParse(request.Address, out MailtoMessage? mailto)
            && await _composer.ComposeAsync(mailto))
        {
            return LinkOutcome.Composed;
        }

        var prompt = new LinkConfirmationViewModel(target, request.LinkText, request.FromJunkMail);
        if (prompt.CanRememberDomain && _trusted.Contains(target.AsciiDomain))
        {
            return Open(target);
        }

        ConfirmationResult result = await _confirmations.ConfirmAsync(prompt.ToConfirmationRequest());
        switch (result.Choice)
        {
            case ConfirmationChoice.Primary when target.Kind == LinkKind.Mail:
                return Copy(target.MailAddress!);
            case ConfirmationChoice.Primary:
                if (result.DontAskAgain && prompt.CanRememberDomain)
                {
                    _trusted.Add(target.AsciiDomain);
                }

                return Open(target);
            case ConfirmationChoice.Secondary:
                return Copy(target.Address);
            default:
                return LinkOutcome.Cancelled;
        }
    }

    private LinkOutcome Open(LinkTarget target) => _opener.TryOpen(target.WebAddress!) ? LinkOutcome.Opened : LinkOutcome.OpenFailed;

    private LinkOutcome Copy(string text) => _clipboard.TrySetText(text) ? LinkOutcome.Copied : LinkOutcome.CopyFailed;
}
