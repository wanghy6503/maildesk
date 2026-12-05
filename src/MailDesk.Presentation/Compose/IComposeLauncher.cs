using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Compose;

/// <summary>
/// 開啟撰寫檢視的唯一入口。閱讀區的草稿卡片、草稿清單、命令與當機復原的通知都經由它開啟草稿，
/// 由撰寫介面決定內嵌在閱讀區或開在獨立視窗（新信一律是獨立視窗；回覆與轉寄依設定），
/// 同一份草稿已經開啟時啟用那一個，不開第二個。
/// </summary>
public interface IComposeLauncher
{
    /// <summary>開啟既有的草稿。草稿已不存在或不是編輯中時不開啟，回傳 <see langword="false"/>。</summary>
    Task<bool> OpenDraftAsync(DraftId draft, CancellationToken cancellationToken = default);

    /// <summary>
    /// 為一封郵件建立回覆、全部回覆、轉寄、以附件轉寄或再次寄送的草稿並開啟；同一封郵件已有編輯中的回覆草稿時沿用它。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> 是新信。</exception>
    Task<bool> StartFromMessageAsync(MessageId source, DraftKind kind, CancellationToken cancellationToken = default);

    /// <summary>建立新信並開啟。</summary>
    /// <param name="viewAccount">目前檢視只屬於一個帳號時是那個帳號，用來決定寄件身分；跨帳號的檢視為 <see langword="null"/>。</param>
    /// <param name="mailto">由 <c>mailto:</c> 網址解析出的內容；沒有時為 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消建立；草稿已建立之後取消不會刪除它。</param>
    Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto = null, CancellationToken cancellationToken = default);
}
