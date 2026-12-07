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
    /// 以選項開啟既有的草稿（例如使用者確認的 AI 提案建立的草稿）。不會寄出任何東西：<see cref="ComposeOpenOptions.FocusSend"/>
    /// 只把焦點放在「傳送」按鈕，仍由使用者按下。草稿已經開啟時啟用它（要求時把焦點移到「傳送」）。
    /// 預設的實作忽略選項，與 <see cref="OpenDraftAsync(DraftId, CancellationToken)"/> 相同。
    /// </summary>
    Task<bool> OpenDraftAsync(DraftId draft, ComposeOpenOptions options, CancellationToken cancellationToken = default) =>
        OpenDraftAsync(draft, cancellationToken);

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

    /// <summary>
    /// 以選項建立新信並開啟（例如 <c>mailto:</c> 的新信以 <see cref="ComposeOpenOptions.SaveWhenLoaded"/> 開啟：內文由程式寫入，
    /// 要在編輯器載入後保存一次）。預設的實作忽略選項，與 <see cref="NewMessageAsync(AccountId?, MailtoMessage?, CancellationToken)"/> 相同。
    /// </summary>
    Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto, ComposeOpenOptions options, CancellationToken cancellationToken = default) =>
        NewMessageAsync(viewAccount, mailto, cancellationToken);
}

/// <summary>開啟撰寫檢視的選項。</summary>
public sealed record ComposeOpenOptions
{
    /// <summary>
    /// 初始焦點放在「傳送」按鈕，而不是收件者、主旨或內文：寄送要求在使用者確認之後開啟，由使用者自己按下傳送。
    /// </summary>
    public bool FocusSend { get; init; }

    /// <summary>
    /// 編輯器載入文件之後立即保存一次（不算使用者的修改）。草稿的文件由程式寫入、還沒有經過編輯器序列化成 HTML 與純文字時使用，
    /// 讓使用者沒有修改就直接寄出時，寄出的也是編輯器序列化的內文。
    /// </summary>
    public bool SaveWhenLoaded { get; init; }
}
