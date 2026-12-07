using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Notifications;

/// <summary>
/// 判斷與呈現一則新郵件通知所需要的事實，在要判斷的那一刻讀取。條件的判斷留給政策，
/// 所以不符合條件的郵件也會出現在結果中（已經不存在的郵件除外）。
/// </summary>
/// <param name="Message">郵件。</param>
/// <param name="Thread">郵件所屬的討論串；按通知開啟時選取它。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="AccountName">帳號的顯示名稱；是空白時改用帳號的位址。</param>
/// <param name="Inbox">帳號的收件匣（使用標籤的帳號是收件匣標籤）；按通知開啟時切到它。</param>
/// <param name="InboxIsLabel">收件匣是標籤而不是資料夾（使用標籤的帳號）。</param>
/// <param name="Sender">寄件者（第一個 From）；沒有 From 時顯示名稱與位址都是空字串。</param>
/// <param name="Subject">主旨；沒有主旨時是空字串。原文，尚未套用顯示的轉換與清理。</param>
/// <param name="Snippet">內文摘要；內文尚未下載時為 <see langword="null"/>。原文，尚未套用顯示的轉換。</param>
/// <param name="IsUnread">目前未讀。</param>
/// <param name="IsInInbox">目前在帳號的收件匣（或帶有收件匣標籤）。</param>
/// <param name="IsFromOwnIdentity">寄件者是帳號本身的位址或它的任何一個寄件身分。</param>
/// <param name="SupportsArchive">帳號有封存的目的地；沒有時通知不顯示「封存」。</param>
/// <param name="IsLocalArchive">
/// 所屬的帳號是只存在這台電腦的本機封存。匯入郵件檔也會寫入新到達的郵件，但那是使用者自己放進來的，不通知。
/// </param>
public sealed record NewMailFacts(
    MessageId Message,
    ThreadId Thread,
    AccountId Account,
    string AccountName,
    FolderId Inbox,
    bool InboxIsLabel,
    EmailAddress Sender,
    string Subject,
    string? Snippet,
    bool IsUnread,
    bool IsInInbox,
    bool IsFromOwnIdentity,
    bool SupportsArchive,
    bool IsLocalArchive);

/// <summary><see cref="INewMailWatch.Arrived"/> 的內容。</summary>
public sealed class NewMailArrivedEventArgs : EventArgs
{
    /// <param name="messages">這次提交中新到達的郵件，至少一封。</param>
    public NewMailArrivedEventArgs(IReadOnlyList<MessageId> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        Messages = messages;
    }

    /// <summary>這次提交中新到達的郵件。</summary>
    public IReadOnlyList<MessageId> Messages { get; }
}

/// <summary>
/// 新郵件通知的資料來源：新到達的郵件、之後郵件的變動，以及判斷通知所需要的事實。
/// 新到達的判斷與規則、智慧整理相同（同步的新郵件步驟在初次同步已完成的資料夾寫入的郵件），
/// 回補、核對、搜尋補抓與本機草稿都不算。
/// </summary>
/// <remarks>
/// 事件可能在任何執行緒上引發（寫入者的執行緒），處理常式必須立即返回。
/// 事件可能在交易最後回復時仍然引發；呼叫端在要判斷時才以 <see cref="ReadAsync"/> 讀取目前的事實，
/// 所以多出來的一次通知不會顯示出通知。
/// </remarks>
public interface INewMailWatch
{
    /// <summary>有新到達的郵件寫入時引發。</summary>
    event EventHandler<NewMailArrivedEventArgs>? Arrived;

    /// <summary>
    /// 任何郵件的內容、旗標或副本改變時引發：已經顯示通知的郵件可能已被讀取、移出收件匣或刪除。
    /// 不帶內容，呼叫端以 <see cref="ReadAsync"/> 重新讀取自己關心的郵件。
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// 讀取這些郵件目前的事實，依傳入的順序；已經不存在、已經沒有任何副本，或所屬帳號沒有收件匣的郵件不在結果中。
    /// </summary>
    /// <param name="messages">要讀取的郵件；是空的時傳回空的結果，不讀取資料庫。</param>
    /// <param name="cancellationToken">取消時擲出 <see cref="OperationCanceledException"/>。</param>
    ValueTask<IReadOnlyList<NewMailFacts>> ReadAsync(IReadOnlyList<MessageId> messages, CancellationToken cancellationToken);
}
